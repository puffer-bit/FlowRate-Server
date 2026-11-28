using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Server.Networking;

/// <summary>
/// Opens TCP tunnels through a SOCKS5 proxy (RFC 1928), with a username and password when the proxy wants them
/// (RFC 1929). The stream that comes back is the tunnel: whatever is written to it reaches the target.
/// </summary>
public static class Socks5Client
{
    private const byte Version = 5;
    private const byte NoAuthentication = 0;
    private const byte UsernamePassword = 2;
    private const byte NoAcceptableMethod = 0xFF;
    private const byte Connect = 1;
    private const byte AddressIPv4 = 1;
    private const byte AddressDomain = 3;
    private const byte AddressIPv6 = 4;
    private const int MaxDomainBytes = 255;

    /// <summary>A tunnel to an address the caller has chosen; the proxy connects to exactly that address.</summary>
    public static Task<Stream> ConnectAsync(Socks5Proxy proxy, IPAddress target, int port,
        CancellationToken cancellationToken = default) =>
        ConnectAsync(proxy, EncodeAddress(target), port, cancellationToken);

    /// <summary>A tunnel to a host the proxy looks up itself.</summary>
    public static Task<Stream> ConnectAsync(Socks5Proxy proxy, string targetHost, int port,
        CancellationToken cancellationToken = default) =>
        IPAddress.TryParse(targetHost, out var address)
            ? ConnectAsync(proxy, address, port, cancellationToken)
            : ConnectAsync(proxy, EncodeDomain(targetHost), port, cancellationToken);

    private static async Task<Stream> ConnectAsync(Socks5Proxy proxy, byte[] address, int port,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            try
            {
                await socket.ConnectAsync(proxy.Host, proxy.Port, cancellationToken);
            }
            catch (SocketException exception)
            {
                throw new Socks5Exception(Socks5Failure.ProxyUnreachable,
                    $"The proxy {proxy} cannot be reached: {exception.Message}", exception);
            }

            var stream = new NetworkStream(socket, ownsSocket: true);
            try
            {
                await NegotiateAsync(stream, proxy, cancellationToken);
                await RequestConnectAsync(stream, address, port, cancellationToken);
                return stream;
            }
            catch (Exception exception) when (exception is (IOException or SocketException) and not Socks5Exception)
            {
                await stream.DisposeAsync();
                throw new Socks5Exception(Socks5Failure.ProtocolError,
                    $"The proxy {proxy} closed the connection: {exception.Message}", exception);
            }
            catch
            {
                await stream.DisposeAsync();
                throw;
            }
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task NegotiateAsync(Stream stream, Socks5Proxy proxy, CancellationToken cancellationToken)
    {
        byte[] greeting = proxy.HasCredentials
            ? [Version, 2, NoAuthentication, UsernamePassword]
            : [Version, 1, NoAuthentication];
        await stream.WriteAsync(greeting, cancellationToken);

        var choice = new byte[2];
        await stream.ReadExactlyAsync(choice, cancellationToken);
        if (choice[0] != Version)
            throw new Socks5Exception(Socks5Failure.ProtocolError, $"{proxy} is not a SOCKS5 proxy.");

        switch (choice[1])
        {
            case NoAuthentication:
                return;
            case UsernamePassword when proxy.HasCredentials:
                await AuthenticateAsync(stream, proxy, cancellationToken);
                return;
            case UsernamePassword or NoAcceptableMethod:
                throw new Socks5Exception(Socks5Failure.AuthenticationRequired,
                    $"The proxy {proxy} wants a username and password.");
            default:
                throw new Socks5Exception(Socks5Failure.ProtocolError,
                    $"The proxy {proxy} chose an authentication method {choice[1]} that was not offered.");
        }
    }

    private static async Task AuthenticateAsync(Stream stream, Socks5Proxy proxy, CancellationToken cancellationToken)
    {
        var username = Encoding.UTF8.GetBytes(proxy.Username!);
        var password = Encoding.UTF8.GetBytes(proxy.Password ?? "");
        if (username.Length is 0 or > Socks5Proxy.MaxCredentialBytes || password.Length > Socks5Proxy.MaxCredentialBytes)
            throw new Socks5Exception(Socks5Failure.AuthenticationFailed, "The credentials of the proxy are too long.");

        var request = new byte[3 + username.Length + password.Length];
        request[0] = 1;
        request[1] = (byte)username.Length;
        username.CopyTo(request, 2);
        request[2 + username.Length] = (byte)password.Length;
        password.CopyTo(request, 3 + username.Length);
        await stream.WriteAsync(request, cancellationToken);

        var reply = new byte[2];
        await stream.ReadExactlyAsync(reply, cancellationToken);
        if (reply[1] != 0)
            throw new Socks5Exception(Socks5Failure.AuthenticationFailed,
                $"The proxy {proxy} did not accept the username and password.");
    }

    private static async Task RequestConnectAsync(Stream stream, byte[] address, int port,
        CancellationToken cancellationToken)
    {
        var request = new byte[3 + address.Length + 2];
        request[0] = Version;
        request[1] = Connect;
        address.CopyTo(request, 3);
        BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(3 + address.Length), (ushort)port);
        await stream.WriteAsync(request, cancellationToken);

        var head = new byte[4];
        await stream.ReadExactlyAsync(head, cancellationToken);
        if (head[0] != Version)
            throw new Socks5Exception(Socks5Failure.ProtocolError, "The proxy answered in another protocol.");
        if (head[1] != 0)
            throw new Socks5Exception(Socks5Failure.ConnectRefused, ReplyText(head[1]), head[1]);

        // The address the proxy bound for the tunnel is of no use here, but it must be read off the stream
        var boundLength = head[3] switch
        {
            AddressIPv4 => 4,
            AddressIPv6 => 16,
            AddressDomain => await ReadByteAsync(stream, cancellationToken),
            _ => throw new Socks5Exception(Socks5Failure.ProtocolError, "The proxy answered with an unknown address type.")
        };
        var bound = new byte[boundLength + 2];
        await stream.ReadExactlyAsync(bound, cancellationToken);
    }

    private static async Task<int> ReadByteAsync(Stream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[1];
        await stream.ReadExactlyAsync(buffer, cancellationToken);
        return buffer[0];
    }

    private static byte[] EncodeAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        return [address.AddressFamily == AddressFamily.InterNetwork ? AddressIPv4 : AddressIPv6, .. bytes];
    }

    private static byte[] EncodeDomain(string host)
    {
        var bytes = Encoding.ASCII.GetBytes(new IdnMapping().GetAscii(host.TrimEnd('.')));
        if (bytes.Length is 0 or > MaxDomainBytes)
            throw new ArgumentException($"The host name '{host}' cannot be sent to a SOCKS5 proxy.", nameof(host));
        return [AddressDomain, (byte)bytes.Length, .. bytes];
    }

    private static string ReplyText(byte code) => code switch
    {
        1 => "The proxy failed.",
        2 => "The proxy does not allow this connection.",
        3 => "The proxy cannot reach the network of the target.",
        4 => "The proxy cannot reach the target.",
        5 => "The target refused the connection made through the proxy.",
        6 => "The connection through the proxy timed out.",
        7 => "The proxy does not support CONNECT.",
        8 => "The proxy does not support this address type.",
        _ => $"The proxy refused the connection (code {code})."
    };
}
