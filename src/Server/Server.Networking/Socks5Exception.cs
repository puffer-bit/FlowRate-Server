namespace Server.Networking;

public enum Socks5Failure
{
    /// <summary>No TCP connection to the proxy itself.</summary>
    ProxyUnreachable,

    /// <summary>The proxy wants credentials, and none were given.</summary>
    AuthenticationRequired,

    /// <summary>The proxy did not accept the credentials.</summary>
    AuthenticationFailed,

    /// <summary>The proxy answered, but could not or would not reach the target.</summary>
    ConnectRefused,

    /// <summary>The other side does not speak SOCKS5, or broke off midway.</summary>
    ProtocolError
}

/// <summary>A tunnel through a SOCKS5 proxy could not be made.</summary>
public sealed class Socks5Exception : IOException
{
    public Socks5Failure Failure { get; }

    /// <summary>The reply code of a refused CONNECT, RFC 1928 section 6.</summary>
    public byte? ReplyCode { get; }

    public Socks5Exception(Socks5Failure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    public Socks5Exception(Socks5Failure failure, string message, byte replyCode) : base(message)
    {
        Failure = failure;
        ReplyCode = replyCode;
    }

    /// <summary>A fault of the proxy or its configuration, rather than of the target behind it.</summary>
    public bool IsProxyFault => Failure is not Socks5Failure.ConnectRefused;
}
