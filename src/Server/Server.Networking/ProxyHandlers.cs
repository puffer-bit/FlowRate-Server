namespace Server.Networking;

/// <summary>Handlers for <see cref="RoutedHttpHandler"/> of services whose hosts need no checks of their own.</summary>
public static class ProxyHandlers
{
    /// <summary>
    /// How long a straight connection, TLS included, may take before <see cref="ProxyMode.Fallback"/> gives up on
    /// it and goes through the proxy.
    /// </summary>
    public static readonly TimeSpan FallbackConnectTimeout = TimeSpan.FromSeconds(2.5);

    /// <summary>How long a connection through the proxy may take: the proxy, its tunnel and TLS through it.</summary>
    public static readonly TimeSpan ProxyConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Straight connections from <paramref name="createDirect"/>, with a shorter connect timeout under
    /// <see cref="ProxyMode.Fallback"/>; tunnels through the proxy to the host by name, so the proxy looks it up.
    /// </summary>
    public static Func<HttpRoute, ProxyRouteOptions, HttpMessageHandler> ByName(Func<SocketsHttpHandler> createDirect,
        TimeSpan? pooledConnectionLifetime = null) =>
        (route, options) =>
        {
            if (route == HttpRoute.Proxy && options.Proxy is { } proxy)
            {
                var tunnelled = ThroughProxy(proxy);
                if (pooledConnectionLifetime is { } lifetime)
                    tunnelled.PooledConnectionLifetime = lifetime;
                return tunnelled;
            }

            var direct = createDirect();
            if (options.EffectiveMode == ProxyMode.Fallback && direct.ConnectTimeout > FallbackConnectTimeout)
                direct.ConnectTimeout = FallbackConnectTimeout;
            return direct;
        };

    /// <summary>A handler whose every connection is a tunnel through the proxy to the host by name.</summary>
    public static SocketsHttpHandler ThroughProxy(Socks5Proxy proxy) => new()
    {
        UseProxy = false,
        ConnectTimeout = ProxyConnectTimeout,
        ConnectCallback = (context, cancellationToken) => new ValueTask<Stream>(
            Socks5Client.ConnectAsync(proxy, context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken))
    };
}
