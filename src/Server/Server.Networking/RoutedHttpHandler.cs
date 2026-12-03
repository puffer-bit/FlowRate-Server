using System.Collections.Concurrent;
using System.Net;

namespace Server.Networking;

/// <summary>
/// Sends each request straight or through a SOCKS5 proxy, as <see cref="ProxyRouteOptions"/> say at the time of the
/// request. The options are read on every request, so a change applies to the next one: the handlers of the old
/// options finish their requests and are dropped a minute later.
/// </summary>
/// <remarks>
/// With <see cref="ProxyMode.Fallback"/> a request goes straight first. When its host cannot be reached — no
/// connection, a broken TLS handshake or 451 Unavailable For Legal Reasons — the same request goes through the
/// proxy, and the host keeps going through it for <see cref="ProxyOnlyLifetime"/>. A connection refused with
/// <see cref="RouteRefusedException"/> is not tried again: the proxy would not make it allowed.
/// </remarks>
public sealed class RoutedHttpHandler : HttpMessageHandler
{
    /// <summary>How long a host reached only through the proxy goes through it before trying straight again.</summary>
    public static readonly TimeSpan ProxyOnlyLifetime = TimeSpan.FromHours(1);

    /// <summary>The route a request took, in its options.</summary>
    public static readonly HttpRequestOptionsKey<HttpRoute> RouteKey = new("FlowRate.HttpRoute");

    private const int MaxRememberedHosts = 10_000;
    private static readonly TimeSpan RetiredRoutesLifetime = TimeSpan.FromMinutes(1);

    private readonly Func<ProxyRouteOptions> _options;
    private readonly Func<HttpRoute, ProxyRouteOptions, HttpMessageHandler> _createHandler;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private Routes? _routes;
    private bool _disposed;

    /// <summary>A host could not be reached straight; the request goes through the proxy. Null for a 451.</summary>
    public Action<Uri, Exception?>? FellBack { get; init; }

    /// <summary>The proxy itself failed: it could not be reached or did not accept the credentials.</summary>
    public Action<Uri, Socks5Exception>? ProxyFailed { get; init; }

    /// <param name="options">Read on every request.</param>
    /// <param name="createHandler">
    /// Makes the handler of one route under given options, such as a <see cref="SocketsHttpHandler"/> whose
    /// connect callback opens a tunnel with <see cref="Socks5Client"/> for <see cref="HttpRoute.Proxy"/>.
    /// </param>
    public RoutedHttpHandler(Func<ProxyRouteOptions> options,
        Func<HttpRoute, ProxyRouteOptions, HttpMessageHandler> createHandler, TimeProvider? time = null)
    {
        _options = options;
        _createHandler = createHandler;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Under fixed options, such as a proxy being tried out.</summary>
    public RoutedHttpHandler(ProxyRouteOptions options,
        Func<HttpRoute, ProxyRouteOptions, HttpMessageHandler> createHandler, TimeProvider? time = null)
        : this(() => options, createHandler, time)
    {
    }

    /// <summary>Whether a request to this host would go through the proxy now.</summary>
    public bool IsProxyOnly(Uri uri) => Current().IsProxyOnly(KeyOf(uri), _time.GetUtcNow());

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request has no address.");
        var routes = Current();

        switch (routes.Options.EffectiveMode)
        {
            case ProxyMode.Off:
                return await SendAsync(routes, HttpRoute.Direct, request, cancellationToken);
            case ProxyMode.Always:
                return await SendThroughProxyAsync(routes, request, cancellationToken);
        }

        var key = KeyOf(uri);
        if (routes.IsProxyOnly(key, _time.GetUtcNow()))
            return await SendThroughProxyAsync(routes, request, cancellationToken);

        HttpResponseMessage response;
        try
        {
            response = await SendAsync(routes, HttpRoute.Direct, request, cancellationToken);
        }
        catch (Exception exception) when (IsUnreachable(exception, cancellationToken))
        {
            routes.RememberProxyOnly(key, _time.GetUtcNow());
            FellBack?.Invoke(uri, exception);
            return await SendThroughProxyAsync(routes, request, cancellationToken);
        }

        if (response.StatusCode != HttpStatusCode.UnavailableForLegalReasons)
            return response;

        response.Dispose();
        routes.RememberProxyOnly(key, _time.GetUtcNow());
        FellBack?.Invoke(uri, null);
        return await SendThroughProxyAsync(routes, request, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendThroughProxyAsync(Routes routes, HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await SendAsync(routes, HttpRoute.Proxy, request, cancellationToken);
        }
        catch (Exception exception) when (Find<Socks5Exception>(exception) is { IsProxyFault: true } fault)
        {
            ProxyFailed?.Invoke(request.RequestUri!, fault);
            throw;
        }
    }

    private static Task<HttpResponseMessage> SendAsync(Routes routes, HttpRoute route, HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        request.Options.Set(RouteKey, route);
        return routes.Get(route).SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Whether a failure says the host cannot be reached on this route, rather than that it answered badly or the
    /// request was called off.
    /// </summary>
    public static bool IsUnreachable(Exception exception, CancellationToken cancellationToken)
    {
        if (Find<RouteRefusedException>(exception) != null)
            return false;

        return exception switch
        {
            HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.NameResolutionError } => true,
            // The connect timeout of SocketsHttpHandler, which covers the TLS handshake too
            OperationCanceledException { InnerException: TimeoutException } => !cancellationToken.IsCancellationRequested,
            _ => false
        };
    }

    public static T? Find<T>(Exception? exception) where T : Exception
    {
        for (; exception != null; exception = exception.InnerException)
            if (exception is T found)
                return found;
        return null;
    }

    private Routes Current()
    {
        var options = _options();
        var routes = _routes;
        if (routes != null && routes.Options.Equals(options))
            return routes;

        Routes? retired;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            routes = _routes;
            if (routes != null && routes.Options.Equals(options))
                return routes;

            retired = routes;
            _routes = routes = new Routes(options, _createHandler);
        }

        // Requests still running on the old handlers end on them
        if (retired != null)
            _ = Task.Delay(RetiredRoutesLifetime, _time).ContinueWith(_ => retired.Dispose(), TaskScheduler.Default);
        return routes;
    }

    private static string KeyOf(Uri uri) => $"{uri.IdnHost}:{uri.Port}";

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            lock (_lock)
            {
                _disposed = true;
                _routes?.Dispose();
                _routes = null;
            }

        base.Dispose(disposing);
    }

    private sealed class Routes : IDisposable
    {
        private readonly Lazy<HttpMessageInvoker> _direct;
        private readonly Lazy<HttpMessageInvoker> _proxy;
        private readonly ConcurrentDictionary<string, DateTimeOffset> _proxyOnlyUntil = new();

        public ProxyRouteOptions Options { get; }

        public Routes(ProxyRouteOptions options, Func<HttpRoute, ProxyRouteOptions, HttpMessageHandler> create)
        {
            Options = options;
            _direct = new(() => new HttpMessageInvoker(create(HttpRoute.Direct, options), disposeHandler: true));
            _proxy = new(() => new HttpMessageInvoker(create(HttpRoute.Proxy, options), disposeHandler: true));
        }

        public HttpMessageInvoker Get(HttpRoute route) => route == HttpRoute.Proxy ? _proxy.Value : _direct.Value;

        public bool IsProxyOnly(string key, DateTimeOffset now)
        {
            if (Options.EffectiveMode == ProxyMode.Always)
                return true;
            if (Options.EffectiveMode == ProxyMode.Off || !_proxyOnlyUntil.TryGetValue(key, out var until))
                return false;
            if (now < until)
                return true;
            _proxyOnlyUntil.TryRemove(KeyValuePair.Create(key, until));
            return false;
        }

        public void RememberProxyOnly(string key, DateTimeOffset now)
        {
            // Many different failing hosts should not grow the memory without end
            if (_proxyOnlyUntil.Count >= MaxRememberedHosts)
                _proxyOnlyUntil.Clear();
            _proxyOnlyUntil[key] = now + ProxyOnlyLifetime;
        }

        public void Dispose()
        {
            if (_direct.IsValueCreated)
                _direct.Value.Dispose();
            if (_proxy.IsValueCreated)
                _proxy.Value.Dispose();
        }
    }
}
