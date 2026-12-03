namespace Server.Networking;

/// <summary>When requests of a service go through the proxy.</summary>
public enum ProxyMode
{
    /// <summary>Never: every request goes straight to its host.</summary>
    Off,

    /// <summary>
    /// When the host cannot be reached straight: no connection, a broken TLS handshake or 451. A host reached only
    /// through the proxy goes through it for a while after.
    /// </summary>
    Fallback,

    /// <summary>Every request.</summary>
    Always
}

/// <summary>The way one request went.</summary>
public enum HttpRoute
{
    Direct,
    Proxy
}

/// <summary>How a service sends its requests; with no proxy, every request goes straight.</summary>
/// <param name="RemoteDns">
/// The proxy is sent host names to look up rather than addresses looked up here. Handlers that always send names
/// ignore it; it is part of the options so that changing it makes new handlers.
/// </param>
public sealed record ProxyRouteOptions(ProxyMode Mode, Socks5Proxy? Proxy, bool RemoteDns = false)
{
    public static ProxyRouteOptions Direct { get; } = new(ProxyMode.Off, null);

    /// <summary>The mode in effect: a mode with no proxy to go through sends everything straight.</summary>
    public ProxyMode EffectiveMode => Proxy == null ? ProxyMode.Off : Mode;
}

/// <summary>
/// A connection refused on purpose, such as to an address that is not allowed. Going through the proxy would
/// not make it allowed, so no other route is tried.
/// </summary>
public class RouteRefusedException(string message) : IOException(message);
