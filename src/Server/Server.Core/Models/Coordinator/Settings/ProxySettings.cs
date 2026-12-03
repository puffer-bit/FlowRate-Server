namespace Server.Core.Models.Coordinator.Settings;

/// <summary>When requests of a service go through the coordinator's proxy.</summary>
public enum ProxyRoute
{
    /// <summary>Never.</summary>
    Off = 0,

    /// <summary>When the host cannot be reached straight.</summary>
    Fallback = 1,

    /// <summary>Every request.</summary>
    Always = 2
}

/// <summary>The services of a coordinator that can go through its proxy.</summary>
public enum ProxyService
{
    /// <summary>Pages and images fetched for link previews.</summary>
    LinkPreviews,

    /// <summary>Push notifications sent straight to Firebase Cloud Messaging.</summary>
    PushFcm,

    /// <summary>Push notifications sent to a push relay.</summary>
    PushRelay
}

/// <summary>
/// A SOCKS5 proxy for the outgoing requests of a coordinator, and which of its services go through it. What is
/// behind the proxy, such as a VLESS or Hysteria2 outbound of sing-box or Xray, is the server administrator's.
/// </summary>
public sealed record CoordinatorProxySettings
{
    public static CoordinatorProxySettings Disabled { get; } = new(null, 0, null, null);

    /// <summary>A host name or an IP address; null when there is no proxy.</summary>
    public string? Host { get; }

    public int Port { get; }
    public string? Username { get; }
    public string? Password { get; }

    /// <summary>
    /// Link previews send the proxy the host name rather than the address checked here, so the proxy looks it up.
    /// That helps where the local DNS answers falsely, but the address is then not checked to be public.
    /// </summary>
    public bool RemoteDns { get; }

    public ProxyRoute LinkPreviews { get; }
    public ProxyRoute PushFcm { get; }
    public ProxyRoute PushRelay { get; }

    public bool IsConfigured => Host != null;

    public CoordinatorProxySettings(string? host, int port, string? username, string? password,
        bool remoteDns = false, ProxyRoute linkPreviews = ProxyRoute.Off, ProxyRoute pushFcm = ProxyRoute.Off,
        ProxyRoute pushRelay = ProxyRoute.Off)
    {
        host = string.IsNullOrWhiteSpace(host) ? null : host.Trim();
        if (host != null)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
        }

        username = string.IsNullOrEmpty(username) ? null : username;
        Host = host;
        Port = host == null ? 0 : port;
        Username = host == null ? null : username;
        Password = host == null || username == null ? null : password;
        RemoteDns = remoteDns;
        LinkPreviews = Defined(linkPreviews);
        PushFcm = Defined(pushFcm);
        PushRelay = Defined(pushRelay);
    }

    /// <summary>The route of a service; with no proxy configured every service goes straight.</summary>
    public ProxyRoute RouteOf(ProxyService service) => !IsConfigured
        ? ProxyRoute.Off
        : service switch
        {
            ProxyService.LinkPreviews => LinkPreviews,
            ProxyService.PushFcm => PushFcm,
            ProxyService.PushRelay => PushRelay,
            _ => throw new ArgumentOutOfRangeException(nameof(service), service, null)
        };

    private static ProxyRoute Defined(ProxyRoute route) =>
        Enum.IsDefined(route) ? route : throw new ArgumentOutOfRangeException(nameof(route), route, null);

    // The password stays out of logs
    public override string ToString() => IsConfigured ? $"socks5://{Host}:{Port}" : "no proxy";
}
