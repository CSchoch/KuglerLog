using System.IO;
using System.Net.Sockets;
using System.Text;
using PLCScribe.Helpers;
using PLCScribe.Models;

namespace PLCScribe.Services;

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
///   04 → Type01 + CRLF = 94 bytes total (Adept; ETX before or after the CRLF)
/// </summary>
public sealed class TcpDebugConnection : IDisposable
{
    // Protocol constants
    private const byte STX = 0x02;
    private const byte ETX = 0x03;
    private const byte SEP = 0x2E;
    private const int HEADER_SIZE = 6;

    private static readonly int[] PayloadSizes = { 0, 85, 90, 1449, 87 }; // index = telegram type

    // Shared epoch for Type02/03 date decoding — avoids per-telegram allocation
    private static readonly DateTime Epoch = new(1991, 12, 31);

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(2);

    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private Task? _connectionTask;

    private const int MaxBusyMs = 50; // longest time without a break for the window

    // Last telegrams handled. The PLC resends them unchanged when an ACK got lost, possibly after
    // a reconnect, so this is kept across connections.
    private const int RecentTelegramCount = 32; // twice the largest send window
    private readonly Queue<byte[]> _recentTelegrams = new();

    private bool _showDate;
    // Prevents raising ConnectionStatusChanged(false) more than once when already disconnected
    private volatile bool _reportedConnected;

    public event EventHandler<LogEntry>? EntryReceived;
    public event EventHandler<bool>? ConnectionStatusChanged;
    public event EventHandler<StatusEventArgs>? StatusMessage;

    /// <summary>
    /// Turns the payload of a type 03 telegram into display text. Awaited before the entry is
    /// raised, so the entry already carries the decoded text.
    /// </summary>
    public Func<int, byte[], Task<string>>? DataDecoder { get; set; }

    public bool IsConnected => _client?.Connected == true;

    public void SetShowDate(bool value) => _showDate = value;

    // ── Connect / Disconnect ────────────────────────────────────────────────

    /// <summary>
    /// Starts connecting and keeps the connection alive: a failed attempt or a dropped
    /// connection is retried until <see cref="DisconnectAsync"/> is called.
    /// </summary>
    public async Task ConnectAsync(string ip, int port)
    {
        await DisconnectAsync();

        _cts = new CancellationTokenSource();
        _connectionTask = RunConnectionAsync(ip, port, _cts.Token);
    }

    public async Task DisconnectAsync()
    {
        _cts?.Cancel();
        if (_connectionTask is not null)
        {
            await _connectionTask;
            _connectionTask = null;
        }
        _cts?.Dispose();
        _cts = null;
        RaiseConnectionStatus(false);
    }

    private async Task RunConnectionAsync(string ip, int port, CancellationToken token)
    {
        string lastError = "";
        while (!token.IsCancellationRequested)
        {
            try
            {
                await OpenAsync(ip, port, token);
                RaiseConnectionStatus(true);
                RaiseStatus($"Verbunden mit {ip}:{port}", isError: false);
                lastError = "";

                await ReceiveLoopAsync(token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                string prefix = _reportedConnected ? "Verbindung getrennt" : "Verbindungsfehler";
                RaiseConnectionStatus(false);
                string error = $"{prefix}: {DescribeError(ex)} – neuer Versuch…";
                RaiseStatus(error, isError: true, isRepeat: error == lastError);
                lastError = error;
            }
            catch (Exception) { /* shutdown requested via token */ }
            finally
            {
                CloseSocket();
            }

            try { await Task.Delay(ReconnectDelay, token); }
            catch (OperationCanceledException) { /* shutdown requested via token */ }
        }
    }

    /// <summary>
    /// German text for a connection error. Messages from .NET and Windows come in English or in
    /// the system language, so socket errors are described by their error code instead.
    /// </summary>
    private static string DescribeError(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is SocketException socketError)
                return socketError.SocketErrorCode switch
                {
                    SocketError.ConnectionRefused  => "Verbindung abgelehnt",
                    SocketError.ConnectionReset or
                    SocketError.NetworkReset or
                    SocketError.ConnectionAborted  => "Verbindung unterbrochen",
                    SocketError.TimedOut           => "Zeitüberschreitung",
                    SocketError.HostUnreachable or
                    SocketError.HostDown           => "Gerät nicht erreichbar",
                    SocketError.NetworkUnreachable or
                    SocketError.NetworkDown        => "Netzwerk nicht erreichbar",
                    SocketError.HostNotFound or
                    SocketError.TryAgain or
                    SocketError.NoData             => "Adresse nicht gefunden",
                    SocketError.AddressNotAvailable => "Ungültige Adresse",
                    SocketError.AccessDenied       => "Zugriff verweigert",
                    var code                       => $"Netzwerkfehler {(int)code}"
                };
            if (e is ArgumentException)
                return "Ungültige IP-Adresse oder ungültiger Port";
        }
        return ex.Message; // our own messages, already German
    }

    private async Task OpenAsync(string ip, int port, CancellationToken token)
    {
        // No ReceiveTimeout: a timeout fires IOException that is indistinguishable from
        // a real disconnect. Cancellation via token handles shutdown instead.
        _client = new TcpClient { SendTimeout = 2000 };
        EnableKeepAlive(_client.Client);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await _client.ConnectAsync(ip, port, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"Keine Antwort von {ip}:{port}");
        }
        _stream = _client.GetStream();
    }

    /// <summary>
    /// Lets Windows ask the controller for a sign of life while nothing is received. Without this a
    /// pulled cable or a controller without power is never noticed, because PLCScribe only answers.
    /// The network part of the controller replies by itself, so its program needs no change.
    /// </summary>
    internal static void EnableKeepAlive(Socket socket)
    {
        // Lost after about 10 seconds: 5 s of silence, then 5 questions, one per second
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 5);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 1);
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 5);
    }

    private void CloseSocket()
    {
        _stream?.Dispose(); _stream = null;
        _client?.Dispose(); _client = null;
    }

    // Only raises the event when the reported state actually changes — prevents double-fire.
    private void RaiseConnectionStatus(bool connected)
    {
        if (_reportedConnected == connected) return;
        _reportedConnected = connected;
        ConnectionStatusChanged?.Invoke(this, connected);
    }

    private void RaiseStatus(string text, bool isError, bool isRepeat = false) =>
        StatusMessage?.Invoke(this, new StatusEventArgs(text, isError, isRepeat));

    // ── Receive loop ─────────────────────────────────────────────────────────

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        var headerBuf = new byte[HEADER_SIZE];
        var singleByte = new byte[1];
        long busySince = Environment.TickCount64;
        while (!token.IsCancellationRequested)
        {
            // ── Step 1: sync to next STX byte ──────────────────────────
            // Read one byte at a time until 0x02 is found. This recovers
            // from framing errors without assuming a specific resync window.
            singleByte[0] = 0;
            while (singleByte[0] != STX)
            {
                int n = await _stream!.ReadAsync(singleByte, token);
                if (n == 0) throw new IOException("Verbindung vom Server getrennt");
            }
            headerBuf[0] = STX;

            // ── Step 2: read remaining 5 header bytes ──────────────────
            await ReadExactAsync(headerBuf, 1, HEADER_SIZE - 1, token);

            byte seq = headerBuf[1];
            string typeStr = Encoding.ASCII.GetString(headerBuf, 3, 2);

            if (!int.TryParse(typeStr, out int telegramType) || telegramType < 1 || telegramType > 4)
            {
                RaiseStatus($"Unbekannter Telegrammtyp: {LogEntry.ToHex(headerBuf.AsSpan(3, 2))}", isError: true);
                // Remaining header bytes [1..5] may contain another STX — loop re-scans them
                // implicitly by reading byte-by-byte again from the stream position.
                continue;
            }

            // ── Step 3: read payload + ETX ─────────────────────────────
            int payloadSize = PayloadSizes[telegramType];
            var payload = new byte[payloadSize + 1]; // +1 for ETX
            await ReadExactAsync(payload, 0, payload.Length, token);

            // Adept appends CRLF to the finished telegram, which puts the ETX in front of it.
            // The S7 blocks end data telegrams one byte early, but send the full length.
            bool etxFound = payload[payloadSize] == ETX
                            || (telegramType == 4 && payload[payloadSize - 2] == ETX)
                            || (telegramType == 3 && payload[payloadSize - 1] == ETX);
            if (!etxFound)
            {
                // Frame boundary is lost — do not process or ACK, re-sync on next STX
                RaiseStatus("Protokollfehler: ETX erwartet — Synchronisierung", isError: true);
                continue;
            }

            // ── Step 4: parse, raise, ACK ──────────────────────────────
            // A resent telegram is only ACKed again. The S7 blocks send up to 15 telegrams before
            // the first answer, so it need not be the last one. The whole telegram is compared, not
            // just the sequence number, because the PLC restarts its numbering on every connection.
            // Sequence number 0 means the sender does not number its telegrams.
            byte[] telegram = [.. headerBuf, .. payload];
            bool isResend = seq != 0 && _recentTelegrams.Any(t => telegram.AsSpan().SequenceEqual(t));
            if (!isResend)
            {
                var entry = await ParseTelegramAsync(telegramType, payload, telegram);
                EntryReceived?.Invoke(this, entry);
                if (entry.Samples is null) EntryReceived?.Invoke(this, LogEntry.CreateRaw(entry.Added, telegram, _showDate));
                _recentTelegrams.Enqueue(telegram);
                if (_recentTelegrams.Count > RecentTelegramCount) _recentTelegrams.Dequeue();
            }

            await SendAckAsync(seq, telegramType, token);

            // This runs on the UI thread, and reading does not wait while data is already there.
            // Without a break the window would freeze until the PLC stops sending.
            if (Environment.TickCount64 - busySince > MaxBusyMs)
            {
                await Task.Delay(1, token);
                busySince = Environment.TickCount64;
            }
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

    private async Task<LogEntry> ParseTelegramAsync(int type, byte[] payload, byte[] telegram)
    {
        try
        {
            return type switch
            {
                1 => ParseType01(payload),
                2 => ParseType02(payload),
                3 => await ParseType03Async(payload, telegram),
                4 => ParseType04(payload),
                _ => throw new InvalidDataException($"Unbekannter Telegrammtyp {type}")
            };
        }
        catch (Exception ex)
        {
            // The telegram is ACKed either way (the PLC gives up after a few unanswered
            // resends), so keep its raw bytes in the log instead of losing the message.
            return LogEntry.Create(DateTime.Now, DateTime.MinValue,
                                   $"Parse-Fehler Typ {type}: {ex.Message}", LogEntry.ToHex(payload), 0,
                                   EntryType.Controller | EntryType.Error, _showDate);
        }
    }

    /// <summary>80-byte message text without spaces and control characters around it.</summary>
    private static string ReadText(byte[] p, int offset)
    {
        string text = ByteHelper.ReadString(p, offset, 80);
        int start = 0, end = text.Length;
        while (start < end && text[start] <= ' ') start++;
        while (end > start && text[end - 1] <= ' ') end--;
        return text[start..end];
    }

    // A PLC that sends zero has no time; the entry then shows none, as in Delphi
    private static DateTime TimeOfDay(int ms) =>
        ms == 0 ? DateTime.MinValue : DateTime.Today.AddMilliseconds(ms);

    private static DateTime DateAndTime(int days, int ms) =>
        days == 0 && ms == 0 ? DateTime.MinValue : Epoch.AddDays(days).AddMilliseconds(ms);

    /// <summary>Type 01: 4-byte time (big-endian, unlike types 02/03) + sep + 80-byte text</summary>
    private LogEntry ParseType01(byte[] p)
    {
        int timeMs  = ByteHelper.ReadInt32BE(p, 0);
        string text = ReadText(p, 5);
        return LogEntry.Create(DateTime.Now, TimeOfDay(timeMs), text, "", 1, EntryType.Controller, _showDate);
    }

    /// <summary>Type 02: 4-byte time + sep + 4-byte date + sep + 80-byte text</summary>
    private LogEntry ParseType02(byte[] p)
    {
        int timeMs  = ByteHelper.ReadInt32LE(p, 0);
        int dateVal = ByteHelper.ReadInt32LE(p, 5);
        string text = ReadText(p, 10);
        var devTime = DateAndTime(dateVal, timeMs);
        return LogEntry.Create(DateTime.Now, devTime, text, "", 2, EntryType.Controller, _showDate);
    }

    /// <summary>
    /// Type 03: like Type02 + 2-byte dataType + 1355-byte binary data.
    /// The binary data is formatted by <see cref="DataDecoder"/>. Without decoded text it stays
    /// empty, as in Delphi; the bytes are in the raw entry.
    /// </summary>
    private async Task<LogEntry> ParseType03Async(byte[] p, byte[] telegram)
    {
        int timeMs     = ByteHelper.ReadInt32LE(p, 0);
        int dateVal    = ByteHelper.ReadInt32LE(p, 5);
        string text    = ReadText(p, 10);
        short dtype    = ByteHelper.ReadInt16LE(p, 91);
        byte[] binData = p.AsSpan(94, 1355).ToArray();

        var devTime = DateAndTime(dateVal, timeMs);
        if (TraceFormat.IsTrace(dtype, binData))
            return LogEntry.CreateSamples(DateTime.Now, text, TraceFormat.Read(devTime, binData), _showDate);

        string data = DataDecoder is null ? "" : await DataDecoder(dtype, binData);

        // Part of the telegram that the raw entry keeps anyway, so it takes no extra memory
        var dataBytes = telegram.AsMemory(HEADER_SIZE + 94, 1355);
        return LogEntry.Create(DateTime.Now, devTime, text, data, 3, EntryType.Controller, _showDate,
                               dtype, dataBytes);
    }

    /// <summary>Type 04: same as Type01 + 2 spare bytes (Adept format)</summary>
    private LogEntry ParseType04(byte[] p)
    {
        int timeMs  = ByteHelper.ReadInt32BE(p, 0);
        string text = ReadText(p, 5);
        return LogEntry.Create(DateTime.Now, TimeOfDay(timeMs), text, "", 4, EntryType.Controller, _showDate);
    }

    // ── ACK sender ───────────────────────────────────────────────────────────

    private async Task SendAckAsync(byte seq, int telegramType, CancellationToken token)
    {
        if (_stream is null) return;

        // ACK type: 11 → type01+04, 12 → type02, 13 → type03
        string ackType  = telegramType == 2 ? "12" : telegramType == 3 ? "13" : "11";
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

    // ── IDisposable ───────────────────────────────────────────────────────────

    public void Dispose()
    {
        // RunConnectionAsync closes the socket itself; closing it here as well unblocks it at once
        _cts?.Cancel();
        CloseSocket();
    }
}

/// <param name="text">Message for the user.</param>
/// <param name="isError">True for connection and protocol errors.</param>
/// <param name="isRepeat">True if a retry failed for the same reason as the attempt before.</param>
public sealed class StatusEventArgs(string text, bool isError, bool isRepeat) : EventArgs
{
    public string Text   { get; } = text;
    public bool IsError  { get; } = isError;
    public bool IsRepeat { get; } = isRepeat;
}
