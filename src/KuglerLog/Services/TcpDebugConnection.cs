using System.IO;
using System.Net.Sockets;
using System.Text;
using KuglerLog.Helpers;
using KuglerLog.Models;

namespace KuglerLog.Services;

/// <summary>
/// Async TCP connection to a PLC/controller debug port.
/// Implements the 4-telegram binary protocol from uDebugCom.pas.
///
/// Frame format:
///   [0x02][seq][0x2E][t][t][0x2E][...payload...][0x03]
///   Header = 6 bytes, Footer = 1 byte (ETX)
///
/// Telegram types:
///   01 → 6 hdr + 85 payload + 1 ETX = 92 bytes total
///   02 → 6 hdr + 90 payload + 1 ETX = 97 bytes total
///   03 → 6 hdr + 1449 payload + 1 ETX = 1456 bytes total
///   04 → 6 hdr + 87 payload + 1 ETX = 94 bytes total (Type01 + 2 spare bytes)
/// </summary>
public sealed class TcpDebugConnection : IDisposable
{
    // Protocol constants
    private const byte STX = 0x02;
    private const byte ETX = 0x03;
    private const byte SEP = 0x2E;
    private const int HEADER_SIZE = 6;

    private static readonly int[] PayloadSizes = { 0, 85, 90, 1449, 87 }; // index = telegram type

    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;

    private bool _showDate;

    public event EventHandler<LogEntry>? EntryReceived;
    public event EventHandler<bool>? ConnectionStatusChanged;
    public event EventHandler<string>? StatusMessage;

    public bool IsConnected => _client?.Connected == true;

    public void SetShowDate(bool value) => _showDate = value;

    // ── Connect / Disconnect ────────────────────────────────────────────────

    public async Task ConnectAsync(string ip, int port, CancellationToken externalToken = default)
    {
        await DisconnectAsync();

        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        var token = _cts.Token;

        _client = new TcpClient();
        _client.ReceiveTimeout = 500;
        _client.SendTimeout    = 500;

        try
        {
            await _client.ConnectAsync(ip, port, token);
            _stream = _client.GetStream();
            ConnectionStatusChanged?.Invoke(this, true);
            StatusMessage?.Invoke(this, $"Verbunden mit {ip}:{port}");

            _receiveTask = ReceiveLoopAsync(token);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(this, $"Verbindungsfehler: {ex.Message}");
            ConnectionStatusChanged?.Invoke(this, false);
            Cleanup();
        }
    }

    public async Task DisconnectAsync()
    {
        _cts?.Cancel();
        if (_receiveTask is not null)
        {
            try { await _receiveTask.ConfigureAwait(false); } catch { /* ignored */ }
        }
        Cleanup();
        ConnectionStatusChanged?.Invoke(this, false);
    }

    private void Cleanup()
    {
        _stream?.Dispose(); _stream = null;
        _client?.Dispose(); _client = null;
        _cts?.Dispose();    _cts    = null;
    }

    // ── Receive loop ─────────────────────────────────────────────────────────

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        var headerBuf = new byte[HEADER_SIZE];
        try
        {
            while (!token.IsCancellationRequested)
            {
                // Read header
                await ReadExactAsync(headerBuf, 0, HEADER_SIZE, token);

                if (headerBuf[0] != STX)
                {
                    StatusMessage?.Invoke(this, "Protokollfehler: STX erwartet");
                    continue;
                }

                byte seq = headerBuf[1];
                // Bytes [3][4] = telegram type as ASCII
                string typeStr = Encoding.ASCII.GetString(headerBuf, 3, 2);

                if (!int.TryParse(typeStr, out int telegramType) || telegramType < 1 || telegramType > 4)
                {
                    StatusMessage?.Invoke(this, $"Unbekannter Telegrammtyp: {typeStr}");
                    continue;
                }

                int payloadSize = PayloadSizes[telegramType];
                var payload = new byte[payloadSize + 1]; // +1 for ETX

                await ReadExactAsync(payload, 0, payload.Length, token);

                if (payload[payloadSize] != ETX)
                {
                    StatusMessage?.Invoke(this, "Protokollfehler: ETX erwartet");
                }

                var entry = ParseTelegram(telegramType, payload, seq);
                if (entry is not null)
                    EntryReceived?.Invoke(this, entry);

                await SendAckAsync(seq, telegramType, token);
            }
        }
        catch (OperationCanceledException) { /* normal shutdown */ }
        catch (IOException ex)
        {
            StatusMessage?.Invoke(this, $"Verbindung getrennt: {ex.Message}");
            ConnectionStatusChanged?.Invoke(this, false);
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(this, $"Empfangsfehler: {ex.Message}");
            ConnectionStatusChanged?.Invoke(this, false);
        }
    }

    private async Task ReadExactAsync(byte[] buf, int offset, int count, CancellationToken token)
    {
        int read = 0;
        while (read < count)
        {
            int n = await _stream!.ReadAsync(buf.AsMemory(offset + read, count - read), token);
            if (n == 0) throw new IOException("Verbindung vom Server getrennt");
            read += n;
        }
    }

    // ── Telegram parsers ──────────────────────────────────────────────────────

    private LogEntry? ParseTelegram(int type, byte[] payload, byte seq)
    {
        try
        {
            return type switch
            {
                1 => ParseType01(payload),
                2 => ParseType02(payload),
                3 => ParseType03(payload),
                4 => ParseType04(payload),
                _ => null
            };
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(this, $"Parse-Fehler Typ {type}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Type 01: 4-byte time + sep + 80-byte text</summary>
    private LogEntry ParseType01(byte[] p)
    {
        int timeMs   = ByteHelper.ReadInt32LE(p, 0);
        string text  = ByteHelper.ReadString(p, 5, 80);
        var devTime  = DateTime.Today.AddMilliseconds(timeMs);
        return LogEntry.Create(DateTime.Now, devTime, text, "", 1, EntryType.App, _showDate);
    }

    /// <summary>Type 02: 4-byte time + sep + 4-byte date + sep + 80-byte text</summary>
    private LogEntry ParseType02(byte[] p)
    {
        int timeMs   = ByteHelper.ReadInt32LE(p, 0);
        int dateVal  = ByteHelper.ReadInt32LE(p, 5);
        string text  = ByteHelper.ReadString(p, 10, 80);

        var epoch    = new DateTime(1991, 12, 31);
        var devTime  = epoch.AddDays(dateVal).AddMilliseconds(timeMs);
        return LogEntry.Create(DateTime.Now, devTime, text, "", 2, EntryType.App, _showDate);
    }

    /// <summary>
    /// Type 03: like Type02 + 2-byte dataType + 1355-byte binary data.
    /// The binary data is formatted using the decoder script (handled by MainViewModel).
    /// </summary>
    private LogEntry ParseType03(byte[] p)
    {
        int timeMs   = ByteHelper.ReadInt32LE(p, 0);
        int dateVal  = ByteHelper.ReadInt32LE(p, 5);
        string text  = ByteHelper.ReadString(p, 10, 80);
        short dtype  = ByteHelper.ReadInt16LE(p, 91);
        byte[] binData = p.AsSpan(94, 1355).ToArray();

        var epoch    = new DateTime(1991, 12, 31);
        var devTime  = epoch.AddDays(dateVal).AddMilliseconds(timeMs);

        // Build hex representation as fallback data string
        var hexSb = new System.Text.StringBuilder(binData.Length * 4);
        foreach (var b in binData) hexSb.Append($"[{b:X2}]");

        var entry = LogEntry.Create(DateTime.Now, devTime, text, hexSb.ToString(), 3, EntryType.Binary, _showDate);

        // Attach raw binary and datatype for decoder processing
        BinaryDataReceived?.Invoke(this, new BinaryDataEventArgs(entry, dtype, binData));
        return entry;
    }

    /// <summary>Type 04: same as Type01 + 2 spare bytes (Adept format)</summary>
    private LogEntry ParseType04(byte[] p)
    {
        int timeMs   = ByteHelper.ReadInt32LE(p, 0);
        string text  = ByteHelper.ReadString(p, 5, 80);
        var devTime  = DateTime.Today.AddMilliseconds(timeMs);
        return LogEntry.Create(DateTime.Now, devTime, text, "", 4, EntryType.App, _showDate);
    }

    // ── ACK sender ───────────────────────────────────────────────────────────

    private async Task SendAckAsync(byte seq, int telegramType, CancellationToken token)
    {
        if (_stream is null) return;

        // ACK type: 11 → type01, 12 → type02, 13 → type03+04
        string ackType = telegramType == 1 ? "11" : telegramType == 2 ? "12" : "13";
        byte[] ackBytes = Encoding.ASCII.GetBytes(ackType);

        var ack = new byte[HEADER_SIZE + 1];
        ack[0] = STX;
        ack[1] = seq;
        ack[2] = SEP;
        ack[3] = ackBytes[0];
        ack[4] = ackBytes[1];
        ack[5] = SEP;
        ack[6] = ETX;

        try
        {
            await _stream.WriteAsync(ack, token);
        }
        catch { /* ignore ACK send failures */ }
    }

    // ── Binary data event ─────────────────────────────────────────────────────

    /// <summary>
    /// Raised for Type03 telegrams so the ViewModel can run the decoder script
    /// and update the entry's Data field.
    /// </summary>
    public event EventHandler<BinaryDataEventArgs>? BinaryDataReceived;

    // ── IDisposable ───────────────────────────────────────────────────────────

    public void Dispose()
    {
        _cts?.Cancel();
        _stream?.Dispose();
        _client?.Dispose();
        _cts?.Dispose();
    }
}

public sealed class BinaryDataEventArgs(LogEntry entry, short dataType, byte[] data) : EventArgs
{
    public LogEntry Entry    { get; } = entry;
    public short DataType    { get; } = dataType;
    public byte[] Data       { get; } = data;
}
