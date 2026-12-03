using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Application.Abstractions.Push;
using Server.Core.Models.Coordinator.Settings;
using Server.Infrastructure.Networking;
using Server.Infrastructure.Options;
using Server.Networking;
using Server.Push;

namespace Server.Infrastructure.Push;

/// <summary>
/// Makes the push sender of each coordinator from the server's push configuration. Each sender has its own
/// connections, which go straight or through the coordinator's proxy as its settings say at the time.
/// </summary>
public sealed class PushSenderFactory : IPushSenderFactory
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(5);

    // The hosts a direct sender talks to: the access token and the messages
    private static readonly Uri[] FcmHosts = [new("https://oauth2.googleapis.com/"), new("https://fcm.googleapis.com/")];

    private readonly PushOptions _options;
    private readonly ILogger _logger;

    public PushTransport Transport { get; }

    public PushSenderFactory(PushOptions options, ILogger<PushSenderFactory>? logger = null)
    {
        _options = options;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        Transport = options.SendsDirectly ? PushTransport.Fcm
            : options.SendsThroughRelay ? PushTransport.Relay
            : PushTransport.None;
    }

    /// <summary>The service of the coordinator's proxy that carries this server's pushes.</summary>
    public ProxyService? Service => Transport switch
    {
        PushTransport.Fcm => ProxyService.PushFcm,
        PushTransport.Relay => ProxyService.PushRelay,
        _ => null
    };

    public IPushSender Create(Func<CoordinatorProxySettings> proxy)
    {
        if (Service is not { } service)
            return new DisabledPushSender();

        var httpClient = CreateHttpClient(() => proxy().ToRouteOptions(service));
        return Transport == PushTransport.Fcm
            ? new FcmPushSender(new FcmClient(httpClient, new ServiceAccountKeyFile(_options.ServiceAccountPath!)), httpClient)
            : new RelayPushSender(httpClient, _options.RelayUrl!);
    }

    /// <summary>
    /// Tries the hosts this server sends pushes to under the given route: any answer over HTTP means they can be
    /// reached. No push is sent.
    /// </summary>
    public async Task<ProxyCheckResult> CheckAsync(ProxyRouteOptions route, CancellationToken cancellationToken = default)
    {
        Uri[] hosts = Transport switch
        {
            PushTransport.Fcm => FcmHosts,
            PushTransport.Relay => [new Uri(new Uri(_options.RelayUrl!), "/")],
            _ => []
        };
        if (hosts.Length == 0)
            return new ProxyCheckResult(false, null, TimeSpan.Zero, null, "This server sends no push notifications.");

        using var httpClient = CreateHttpClient(() => route);
        var started = TimeProvider.System.GetTimestamp();
        HttpRoute? taken = null;
        foreach (var host in hosts)
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, host);
            try
            {
                using var response = await httpClient.SendAsync(request, cancellationToken);
                taken = request.Options.TryGetValue(RoutedHttpHandler.RouteKey, out var route1) ? route1 : taken;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                taken = request.Options.TryGetValue(RoutedHttpHandler.RouteKey, out var route2) ? route2 : taken;
                return new ProxyCheckResult(false, taken, TimeProvider.System.GetElapsedTime(started), null,
                    $"{host.Host}: {ProxyCheckResult.Describe(exception)}");
            }
        }

        return new ProxyCheckResult(true, taken, TimeProvider.System.GetElapsedTime(started),
            string.Join(", ", hosts.Select(host => host.Host)) + " answered", null);
    }

    private HttpClient CreateHttpClient(Func<ProxyRouteOptions> route)
    {
        var log = new ProxyRouteLog(_logger, "Push notifications");
        var handler = new RoutedHttpHandler(route,
            ProxyHandlers.ByName(() => new SocketsHttpHandler { PooledConnectionLifetime = PooledConnectionLifetime },
                PooledConnectionLifetime))
        {
            FellBack = log.FellBack,
            ProxyFailed = log.ProxyFailed
        };
        return new HttpClient(handler, disposeHandler: true) { Timeout = RequestTimeout };
    }
}
