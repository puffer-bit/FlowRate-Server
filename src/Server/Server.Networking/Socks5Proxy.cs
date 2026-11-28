using System.Text;

namespace Server.Networking;

/// <summary>A SOCKS5 proxy, with the credentials it wants or none.</summary>
/// <param name="Host">A host name or an IP address, without a scheme or port.</param>
public sealed record Socks5Proxy(string Host, int Port, string? Username = null, string? Password = null)
{
    /// <summary>The longest name and password SOCKS5 can carry, in UTF-8 bytes (RFC 1929).</summary>
    public const int MaxCredentialBytes = 255;

    public bool HasCredentials => !string.IsNullOrEmpty(Username);

    /// <summary>
    /// Reads a proxy from a URL like <c>socks5://user:password@host:1080</c>. <c>socks5h</c> is taken as well: the
    /// proxy always gets what the caller decides to send it, so the two mean the same here.
    /// </summary>
    public static bool TryParse(string? url, out Socks5Proxy? proxy, out string? error)
    {
        proxy = null;
        error = null;

        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("socks5" or "socks5h"))
        {
            error = "Use a URL like socks5://user:password@host:1080.";
            return false;
        }

        if (uri.Port is < 1 or > ushort.MaxValue)
        {
            error = "The URL must name the port of the proxy.";
            return false;
        }

        if (uri.AbsolutePath is not ("" or "/") || uri.Query.Length > 0)
        {
            error = "The URL of a proxy has only a host, a port and credentials.";
            return false;
        }

        string? username = null, password = null;
        if (uri.UserInfo.Length > 0)
        {
            var separator = uri.UserInfo.IndexOf(':');
            username = Uri.UnescapeDataString(separator < 0 ? uri.UserInfo : uri.UserInfo[..separator]);
            password = separator < 0 ? "" : Uri.UnescapeDataString(uri.UserInfo[(separator + 1)..]);
        }

        if (!AreCredentialsValid(username, password, out error))
            return false;

        proxy = new Socks5Proxy(uri.IdnHost, uri.Port, string.IsNullOrEmpty(username) ? null : username,
            string.IsNullOrEmpty(username) ? null : password);
        return true;
    }

    /// <summary>A name with a password of 1–255 bytes each, or neither.</summary>
    public static bool AreCredentialsValid(string? username, string? password, out string? error)
    {
        error = null;
        if (string.IsNullOrEmpty(username))
        {
            if (!string.IsNullOrEmpty(password))
                error = "A password needs a username.";
            return error == null;
        }

        if (Encoding.UTF8.GetByteCount(username) > MaxCredentialBytes)
            error = $"The username cannot be longer than {MaxCredentialBytes} bytes.";
        else if (string.IsNullOrEmpty(password))
            error = "A username needs a password.";
        else if (Encoding.UTF8.GetByteCount(password) > MaxCredentialBytes)
            error = $"The password cannot be longer than {MaxCredentialBytes} bytes.";
        return error == null;
    }

    // The password stays out of logs and exception messages
    public override string ToString() => $"socks5://{Host}:{Port}";
}
