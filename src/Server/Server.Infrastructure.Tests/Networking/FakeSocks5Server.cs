using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Server.Infrastructure.Tests.Networking;

/// <summary>
/// A SOCKS5 proxy on loopback for tests. It records what it is asked for and connects every tunnel to
/// <see cref="Forward"/>, whatever the target, so that a test can stand a local server in for any host.
/// </summary>
public sealed class FakeSocks5Server : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _accepting;

    /// <summary>Where tunnels go; null refuses every CONNECT with "host unreachable".</summary>
    public IPEndPoint? Forward { get; set; }

    /// <summary>Credentials the proxy wants; null wants none.</summary>
    public (string Username, string Password)? Credentials { get; init; }

    /// <summary>The targets asked for: an address or a host name, and the port.</summary>
    public ConcurrentQueue<(string Target, bool IsDomain, int Port)> Requests { get; } = new();

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public FakeSocks5Server(IPEndPoint? forward = null)
    {
        Forward = forward;
        _listener.Start();
        _accepting = Task.Run(AcceptAsync);
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stopping.Token);
            }
            catch
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                    try
                    {
                        await ServeAsync(client.GetStream());
                    }
                    catch
                    {
                        // A test that ends midway closes its side
                    }
            });
        }
    }

    private async Task ServeAsync(NetworkStream stream)
    {
        var token = _stopping.Token;
        var head = await ReadAsync(stream, 2, token);
        var methods = await ReadAsync(stream, head[1], token);

        if (Credentials is { } wanted)
        {
            if (!methods.Contains((byte)2))
            {
                await stream.WriteAsync(new byte[] { 5, 0xFF }, token);
                return;
            }

            await stream.WriteAsync(new byte[] { 5, 2 }, token);
            await ReadAsync(stream, 1, token);
            var username = Encoding.UTF8.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1, token))[0], token));
            var password = Encoding.UTF8.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1, token))[0], token));
            var accepted = username == wanted.Username && password == wanted.Password;
            await stream.WriteAsync(new byte[] { 1, (byte)(accepted ? 0 : 1) }, token);
            if (!accepted)
                return;
        }
        else
            await stream.WriteAsync(new byte[] { 5, 0 }, token);

        var request = await ReadAsync(stream, 4, token);
        string target;
        var isDomain = false;
        switch (request[3])
        {
            case 1:
                target = new IPAddress(await ReadAsync(stream, 4, token)).ToString();
                break;
            case 4:
                target = new IPAddress(await ReadAsync(stream, 16, token)).ToString();
                break;
            default:
                target = Encoding.ASCII.GetString(await ReadAsync(stream, (await ReadAsync(stream, 1, token))[0], token));
                isDomain = true;
                break;
        }

        var port = BinaryPrimitives.ReadUInt16BigEndian(await ReadAsync(stream, 2, token));
        Requests.Enqueue((target, isDomain, port));

        if (Forward == null)
        {
            await stream.WriteAsync(new byte[] { 5, 4, 0, 1, 0, 0, 0, 0, 0, 0 }, token);
            return;
        }

        using var upstream = new TcpClient();
        await upstream.ConnectAsync(Forward, token);
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, token);

        var upstreamStream = upstream.GetStream();
        await Task.WhenAny(stream.CopyToAsync(upstreamStream, token), upstreamStream.CopyToAsync(stream, token));
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int count, CancellationToken token)
    {
        var buffer = new byte[count];
        await stream.ReadExactlyAsync(buffer, token);
        return buffer;
    }

    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        _listener.Stop();
        await _accepting;
    }
}

/// <summary>A plain HTTP server on loopback that answers every request the same and records them.</summary>
public sealed class FakeHttpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _accepting;
    private readonly string _response;

    /// <summary>The request line and headers of each request.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    public IPEndPoint EndPoint => (IPEndPoint)_listener.LocalEndpoint;

    public FakeHttpServer(string contentType, string body, int status = 200)
    {
        var bytes = Encoding.UTF8.GetByteCount(body);
        _response = $"HTTP/1.1 {status} X\r\nContent-Type: {contentType}\r\nContent-Length: {bytes}\r\nConnection: close\r\n\r\n{body}";
        _listener.Start();
        _accepting = Task.Run(AcceptAsync);
    }

    private async Task AcceptAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stopping.Token);
            }
            catch
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                    try
                    {
                        var stream = client.GetStream();
                        var head = new StringBuilder();
                        var buffer = new byte[1];
                        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                        {
                            if (await stream.ReadAsync(buffer, _stopping.Token) == 0)
                                return;
                            head.Append((char)buffer[0]);
                        }

                        var text = head.ToString();
                        Requests.Enqueue(text);
                        var length = text.Split("\r\n")
                            .Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            .Select(line => int.Parse(line["Content-Length:".Length..].Trim()))
                            .FirstOrDefault();
                        if (length > 0)
                            await stream.ReadExactlyAsync(new byte[length], _stopping.Token);

                        await stream.WriteAsync(Encoding.UTF8.GetBytes(_response), _stopping.Token);
                    }
                    catch
                    {
                    }
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        _listener.Stop();
        await _accepting;
    }
}
