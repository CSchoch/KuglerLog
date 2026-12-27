using System.Net.Sockets;
using System.Reflection;
using PLCScribe.Models;
using PLCScribe.Services;
using PLCScribe.Tests.Support;
using Xunit;

namespace PLCScribe.Tests.Services;

public sealed class TcpDebugConnectionTests : IDisposable
{
    private static readonly DateTime Time = new(2026, 12, 24, 10, 20, 30, 123);

    private readonly SimulatedPlc _plc = new();
    private readonly TcpDebugConnection _connection = new();
    private readonly List<LogEntry> _all = [];
    private readonly List<StatusEventArgs> _status = [];
    private readonly List<bool> _connected = [];

    public TcpDebugConnectionTests()
    {
        _connection.EntryReceived           += (_, e) => { lock (_all) _all.Add(e); };
        _connection.StatusMessage           += (_, e) => { lock (_status) _status.Add(e); };
        _connection.ConnectionStatusChanged += (_, e) => { lock (_connected) _connected.Add(e); };
    }

    public void Dispose()
    {
        _connection.Dispose();
        _plc.Dispose();
    }

    /// <summary>Received messages without the raw entries.</summary>
    private LogEntry[] Messages { get { lock (_all) return _all.Where(e => e.RawBytes is null).ToArray(); } }

    private string[] Errors { get { lock (_status) return _status.Where(s => s.IsError).Select(s => s.Text).ToArray(); } }

    private async Task ConnectAsync()
    {
        await _connection.ConnectAsync(SimulatedPlc.Ip, _plc.Port);
        await _plc.AcceptAsync();
    }

    // ── Telegrams ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Samples_come_as_one_entry_without_a_raw_entry()
    {
        await ConnectAsync();
        Assert.Equal("1:13", await _plc.SendAndReadAckAsync(Telegram.Trace(1, "Achse 1", Time, 3, 360, 1.5f, 2)));
        var entry = Assert.Single(_all);
        Assert.Equal(("Achse 1", Time, "10:20:30:123", "Steuerung, Binär"),
                     (entry.Text, entry.DeviceTime, entry.DeviceTimeFormatted, entry.EntryTypeLabel));
        Assert.Equal([1.5f, 2], entry.Samples!.Values);
    }

    [Fact]
    public async Task Damaged_samples_are_kept_as_an_error()
    {
        await ConnectAsync();
        Assert.Equal("1:13", await _plc.SendAndReadAckAsync(Telegram.Type03(1, "Achse 1", Time, -2, [.. "KT"u8, 2])));
        Assert.StartsWith("Parse-Fehler Typ 3: Trace-Format 2", Messages.Single().Text);
    }

    [Fact]
    public async Task Receives_all_telegram_types_and_answers_them()
    {
        _connection.SetShowDate(true);
        await ConnectAsync();
        Assert.Equal("1:11", await _plc.SendAndReadAckAsync(Telegram.Type01(1, "Eins", Time.TimeOfDay)));
        Assert.Equal("2:12", await _plc.SendAndReadAckAsync(Telegram.Type02(2, " Zwei ü\r\n ", Time)));
        Assert.Equal("3:13", await _plc.SendAndReadAckAsync(Telegram.Type03(3, "Drei", Time, 7, [1, 2])));
        Assert.Equal("4:11", await _plc.SendAndReadAckAsync(Telegram.Type04(4, "Vier", Time.TimeOfDay)));

        Assert.True(_connection.IsConnected);
        Assert.Equal(["Eins", "Zwei ü", "Drei", "Vier"], Messages.Select(e => e.Text));
        Assert.Equal([1, 2, 3, 4], Messages.Select(e => e.TelegramType));
        Assert.Equal(["10:20:30:123", "24.12.2026 10:20:30:123", "24.12.2026 10:20:30:123", "10:20:30:123"],
                     Messages.Select(e => e.DeviceTimeFormatted));
        Assert.Equal(7, Messages[2].DataType);
        Assert.Equal([1, 2, 0], Messages[2].DataBytes[..3].ToArray());
        Assert.Equal("", Messages[2].Data); // no decoder
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Every_message_is_followed_by_its_raw_telegram()
    {
        await ConnectAsync();
        byte[] telegram = Telegram.Type02(1, "a", Time);
        await _plc.SendAndReadAckAsync(telegram);
        Assert.Equal(2, _all.Count);
        Assert.Equal(telegram, _all[1].RawBytes);
    }

    [Fact]
    public async Task Decoder_gets_type_and_bytes_of_a_data_message()
    {
        _connection.DataDecoder = (type, data) => Task.FromResult($"{type}: {data[0]} {data[1354]}");
        var data = new byte[1355];
        (data[0], data[1354]) = (5, 6);
        await ConnectAsync();
        await _plc.SendAndReadAckAsync(Telegram.Type03(1, "Daten", Time, -3, data));
        Assert.Equal("-3: 5 6", Messages.Single().Data);
    }

    [Fact]
    public async Task Message_is_kept_if_the_decoder_fails()
    {
        _connection.DataDecoder = (_, _) => throw new InvalidOperationException("kaputt");
        await ConnectAsync();
        Assert.Equal("1:13", await _plc.SendAndReadAckAsync(Telegram.Type03(1, "Daten", Time, 7, [])));
        var entry = Messages.Single();
        Assert.Equal("Parse-Fehler Typ 3: kaputt", entry.Text);
        Assert.Equal(EntryType.Controller | EntryType.Error, entry.EntryType);
        Assert.Contains("[44][61][74][65][6E]", entry.Data); // "Daten"
    }

    [Fact]
    public async Task Plc_without_a_clock_gives_no_time()
    {
        await ConnectAsync();
        await _plc.SendAndReadAckAsync(Telegram.Type01(1, "a", TimeSpan.Zero));
        await _plc.SendAndReadAckAsync(Telegram.Type02(2, "b", null));
        Assert.All(Messages, e => Assert.Equal("", e.DeviceTimeFormatted));
    }

    [Fact]
    public async Task End_mark_may_be_early_as_the_S7_and_Adept_send_it()
    {
        await ConnectAsync();
        byte[] s7 = Telegram.Type03(1, "S7", Time, 7, []);
        (s7[^2], s7[^1]) = (0x03, 0x00);
        Assert.Equal("1:13", await _plc.SendAndReadAckAsync(s7));

        byte[] adept = Telegram.Type04(2, "Adept", Time.TimeOfDay);
        (adept[^3], adept[^2], adept[^1]) = (0x0D, 0x0A, 0x03);
        Assert.Equal("2:11", await _plc.SendAndReadAckAsync(adept));
        Assert.Equal(["S7", "Adept"], Messages.Select(e => e.Text));
    }

    // ── Resent telegrams ──────────────────────────────────────────────────────

    [Fact]
    public async Task Resent_telegrams_are_answered_but_not_shown_twice()
    {
        await ConnectAsync();
        byte[] first = Telegram.Type02(1, "Eins", Time), second = Telegram.Type02(2, "Zwei", Time);
        foreach (byte[] telegram in new[] { first, second, first, second })
            Assert.Equal($"{telegram[1]}:12", await _plc.SendAndReadAckAsync(telegram));
        Assert.Equal(["Eins", "Zwei"], Messages.Select(e => e.Text));
    }

    [Fact]
    public async Task Same_text_without_a_number_is_a_new_message()
    {
        await ConnectAsync();
        byte[] telegram = Telegram.Type01(0, "Eins", Time.TimeOfDay);
        await _plc.SendAndReadAckAsync(telegram);
        await _plc.SendAndReadAckAsync(telegram);
        Assert.Equal(2, Messages.Length);
    }

    [Fact]
    public async Task Only_the_last_telegrams_are_remembered()
    {
        await ConnectAsync();
        byte[][] telegrams = Enumerable.Range(1, 33).Select(i => Telegram.Type02((byte)i, $"Nr. {i}", Time)).ToArray();
        await _plc.SendAsync([.. telegrams, telegrams[32], telegrams[0]]);
        for (int i = 0; i < 35; i++) await _plc.ReadAckAsync();
        Assert.Equal(34, Messages.Length);
        Assert.Equal("Nr. 1", Messages[^1].Text);
    }

    // ── Damaged data ──────────────────────────────────────────────────────────

    [Fact]
    public async Task Finds_the_next_telegram_after_rubbish()
    {
        await ConnectAsync();
        byte[] unknownType = [0x02, 9, 0x2E, (byte)'0', (byte)'9', 0x2E];
        byte[] noNumber    = [0x02, 9, 0x2E, (byte)'x', (byte)'y', 0x2E];
        byte[] withoutEnd  = Telegram.Type01(1, "kaputt", Time.TimeOfDay);
        withoutEnd[^1] = 0xFF;
        await _plc.SendAsync([0xFF, 0x00], unknownType, noNumber, withoutEnd);
        Assert.Equal("2:11", await _plc.SendAndReadAckAsync(Telegram.Type01(2, "gut", Time.TimeOfDay)));

        Assert.Equal(["gut"], Messages.Select(e => e.Text));
        Assert.Equal(["Unbekannter Telegrammtyp: [30][39]", "Unbekannter Telegrammtyp: [78][79]",
                      "Protokollfehler: ETX erwartet — Synchronisierung"], Errors);
    }

    // ── Connection ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, "Verbindung getrennt: Verbindung vom Server getrennt – neuer Versuch…")]
    [InlineData(true, "Verbindung getrennt: Verbindung unterbrochen – neuer Versuch…")]
    public async Task Connects_again_after_a_dropped_connection(bool reset, string expected)
    {
        await ConnectAsync();
        byte[] telegram = Telegram.Type02(1, "Vorher", Time);
        await _plc.SendAndReadAckAsync(telegram);
        _plc.Drop(reset);
        await _plc.AcceptAsync();
        await _plc.SendAndReadAckAsync(telegram); // the PLC did not get the answer
        await _plc.SendAndReadAckAsync(Telegram.Type02(2, "Nachher", Time));

        Assert.Equal(["Vorher", "Nachher"], Messages.Select(e => e.Text));
        Assert.Equal([expected], Errors);
        Assert.Equal([true, false, true], _connected);
    }

    [Fact]
    public async Task Connection_lost_in_the_middle_of_a_telegram_is_noticed()
    {
        await ConnectAsync();
        await _plc.SendAsync(Telegram.Type02(1, "halb", Time)[..50]);
        _plc.Drop();
        await Wait.Until(() => Errors.Length > 0, "error message");
        Assert.Empty(Messages);
    }

    [Fact]
    public async Task Keeps_trying_while_the_plc_is_off()
    {
        _plc.Dispose();
        await _connection.ConnectAsync(SimulatedPlc.Ip, _plc.Port);
        await Wait.Until(() => { lock (_status) return _status.Count >= 2; }, "second attempt");
        Assert.False(_connection.IsConnected);
        Assert.False(_status[0].IsRepeat);
        // Windows needs about two seconds to refuse, so it can also be the time limit of the program.
        // The two can alternate, and only the same error again is a repeat.
        Assert.Equal(_status[1].Text == _status[0].Text, _status[1].IsRepeat);
        Assert.All(Errors, e => Assert.Matches("^Verbindungsfehler: (Verbindung abgelehnt|Keine Antwort von .*) – neuer Versuch…$", e));

        using var plc = new SimulatedPlc(_plc.Port);
        await plc.AcceptAsync();
        await Wait.Until(() => _connected.Contains(true), "connection");
    }

    [Fact]
    public async Task Disconnect_ends_the_connection_and_the_retries()
    {
        await ConnectAsync();
        await Wait.Until(() => _connected.Count == 1, "connection");
        await _connection.DisconnectAsync();
        await _connection.DisconnectAsync();
        Assert.False(_connection.IsConnected);
        Assert.Equal([true, false], _connected);
        Assert.Empty(Errors);
    }

    [Fact]
    public async Task Invalid_port_is_reported()
    {
        await _connection.ConnectAsync(SimulatedPlc.Ip, 70_000);
        await Wait.Until(() => Errors.Length > 0, "error message");
        Assert.Equal("Verbindungsfehler: Ungültige IP-Adresse oder ungültiger Port – neuer Versuch…", Errors[0]);
    }

    [Fact]
    public async Task Address_that_does_not_answer_is_reported()
    {
        // Reserved for documentation (RFC 5737), so there is never a device
        await _connection.ConnectAsync("192.0.2.1", 5000);
        await Wait.Until(() => Errors.Length > 0, "error message");
        Assert.StartsWith("Verbindungsfehler: ", Errors[0]);
        await _connection.DisconnectAsync();
    }

    [Fact]
    public void Silent_controller_is_asked_for_a_sign_of_life()
    {
        // A pulled cable can't be caused on one computer, so only the settings are checked
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        TcpDebugConnection.EnableKeepAlive(socket);
        int Tcp(SocketOptionName name) => (int)socket.GetSocketOption(SocketOptionLevel.Tcp, name)!;
        Assert.NotEqual(0, (int)socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive)!);
        Assert.Equal((5, 1, 5), (Tcp(SocketOptionName.TcpKeepAliveTime), Tcp(SocketOptionName.TcpKeepAliveInterval),
                                 Tcp(SocketOptionName.TcpKeepAliveRetryCount)));
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused, "Verbindung abgelehnt")]
    [InlineData(SocketError.ConnectionReset, "Verbindung unterbrochen")]
    [InlineData(SocketError.ConnectionAborted, "Verbindung unterbrochen")]
    [InlineData(SocketError.NetworkReset, "Verbindung unterbrochen")]
    [InlineData(SocketError.TimedOut, "Zeitüberschreitung")]
    [InlineData(SocketError.HostUnreachable, "Gerät nicht erreichbar")]
    [InlineData(SocketError.HostDown, "Gerät nicht erreichbar")]
    [InlineData(SocketError.NetworkUnreachable, "Netzwerk nicht erreichbar")]
    [InlineData(SocketError.NetworkDown, "Netzwerk nicht erreichbar")]
    [InlineData(SocketError.HostNotFound, "Adresse nicht gefunden")]
    [InlineData(SocketError.TryAgain, "Adresse nicht gefunden")]
    [InlineData(SocketError.NoData, "Adresse nicht gefunden")]
    [InlineData(SocketError.AddressNotAvailable, "Ungültige Adresse")]
    [InlineData(SocketError.AccessDenied, "Zugriff verweigert")]
    [InlineData(SocketError.MessageSize, "Netzwerkfehler 10040")]
    public void Network_errors_have_german_texts(SocketError code, string expected)
    {
        // Most of these can't be caused on one computer
        var describe = typeof(TcpDebugConnection).GetMethod("DescribeError", BindingFlags.NonPublic | BindingFlags.Static)!;
        var error = new InvalidOperationException("outer", new SocketException((int)code));
        Assert.Equal(expected, describe.Invoke(null, [error]));
    }
}
