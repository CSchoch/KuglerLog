using System.Net;
using System.Net.Sockets;

namespace KuglerLog.Tests.Support;

/// <summary>Stands in for a controller: listens on a free local port and sends telegrams.</summary>
public sealed class SimulatedPlc : IDisposable
{
    public const string Ip = "127.0.0.1";

    private readonly TcpListener _listener;
    private TcpClient? _client;

    /// <param name="port">Port of an earlier simulated PLC that was switched off, or 0 for a free one.</param>
    public SimulatedPlc(int port = 0)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
    }

    public int Port { get; }

    /// <summary>Waits until KuglerLog has connected.</summary>
    public async Task AcceptAsync() =>
        _client = await _listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(20));

    public async Task SendAsync(params byte[][] telegrams) =>
        await _client!.GetStream().WriteAsync(telegrams.SelectMany(t => t).ToArray());

    /// <summary>Reads one answer (7 bytes) and returns its sequence number and type, such as "5:12".</summary>
    public async Task<string> ReadAckAsync()
    {
        var ack = new byte[7];
        await _client!.GetStream().ReadExactlyAsync(ack).AsTask().WaitAsync(TimeSpan.FromSeconds(20));
        if (ack[0] != 0x02 || ack[2] != 0x2E || ack[5] != 0x2E || ack[6] != 0x03)
            throw new InvalidOperationException($"Invalid answer {Convert.ToHexString(ack)}");
        return $"{ack[1]}:{(char)ack[3]}{(char)ack[4]}";
    }

    public async Task<string> SendAndReadAckAsync(byte[] telegram)
    {
        await SendAsync(telegram);
        return await ReadAckAsync();
    }

    /// <summary>Drops the connection, but keeps listening.</summary>
    /// <param name="reset">True to break it off like a controller that loses power.</param>
    public void Drop(bool reset = false)
    {
        if (reset) _client!.Client.Close(0);
        _client?.Dispose();
        _client = null;
    }

    public void Dispose()
    {
        _client?.Dispose();
        _listener.Dispose();
    }
}
