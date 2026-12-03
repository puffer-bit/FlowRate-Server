using System.Net;
using Microsoft.Extensions.Time.Testing;
using Server.Networking;
using Xunit;

namespace Server.Infrastructure.Tests.Networking;

public class RoutedHttpHandlerTests
{
    private static readonly Socks5Proxy Proxy = new("127.0.0.1", 1080);

    /// <summary>Stands in for the handler of one route: answers or fails as told, and counts its requests.</summary>
    private sealed class Route(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public bool IsDisposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(answer(request));
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class Routes
    {
        public List<(HttpRoute Way, ProxyRouteOptions Options, Route Handler)> Made { get; } = [];
        public Func<HttpRequestMessage, HttpResponseMessage> Direct { get; set; } = _ => new(HttpStatusCode.OK);
        public Func<HttpRequestMessage, HttpResponseMessage> Proxied { get; set; } = _ => new(HttpStatusCode.OK);

        public HttpMessageHandler Create(HttpRoute way, ProxyRouteOptions options)
        {
            var handler = new Route(request => way == HttpRoute.Proxy ? Proxied(request) : Direct(request));
            Made.Add((way, options, handler));
            return handler;
        }

        public int RequestsOf(HttpRoute way) => Made.Where(made => made.Way == way).Sum(made => made.Handler.Requests);
    }

    private static HttpResponseMessage Unreachable(HttpRequestMessage _) =>
        throw new HttpRequestException(HttpRequestError.ConnectionError, "No route to host");

    private static async Task<HttpRoute> SendAsync(HttpClient client, string url = "https://example.com/")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await client.SendAsync(request);
        return request.Options.TryGetValue(RoutedHttpHandler.RouteKey, out var route) ? route : (HttpRoute)(-1);
    }

    [Theory]
    [InlineData(ProxyMode.Off, HttpRoute.Direct)]
    [InlineData(ProxyMode.Always, HttpRoute.Proxy)]
    [InlineData(ProxyMode.Fallback, HttpRoute.Direct)]
    public async Task EveryMode_TakesItsRoute(ProxyMode mode, HttpRoute expected)
    {
        var routes = new Routes();
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(mode, Proxy), routes.Create));

        Assert.Equal(expected, await SendAsync(client));
    }

    [Fact]
    public async Task AModeWithoutAProxy_GoesStraight()
    {
        var routes = new Routes();
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Always, null), routes.Create));

        Assert.Equal(HttpRoute.Direct, await SendAsync(client));
    }

    [Fact]
    public async Task Fallback_GoesThroughTheProxy_WhenTheHostCannotBeReached_AndKeepsDoingSo()
    {
        var time = new FakeTimeProvider();
        var routes = new Routes { Direct = Unreachable };
        var fellBack = new List<Uri>();
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Fallback, Proxy),
            routes.Create, time) { FellBack = (uri, _) => fellBack.Add(uri) });

        Assert.Equal(HttpRoute.Proxy, await SendAsync(client));
        Assert.Equal(HttpRoute.Proxy, await SendAsync(client, "https://example.com/other"));

        Assert.Equal(1, routes.RequestsOf(HttpRoute.Direct));
        Assert.Equal(2, routes.RequestsOf(HttpRoute.Proxy));
        Assert.Single(fellBack);

        // After a while the host is tried straight again
        routes.Direct = _ => new HttpResponseMessage(HttpStatusCode.OK);
        time.Advance(RoutedHttpHandler.ProxyOnlyLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpRoute.Direct, await SendAsync(client));
    }

    [Fact]
    public async Task Fallback_RemembersHostsApart()
    {
        var routes = new Routes { Direct = request => request.RequestUri!.Host == "blocked.example"
            ? Unreachable(request)
            : new HttpResponseMessage(HttpStatusCode.OK) };
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Fallback, Proxy), routes.Create));

        Assert.Equal(HttpRoute.Proxy, await SendAsync(client, "https://blocked.example/"));
        Assert.Equal(HttpRoute.Direct, await SendAsync(client, "https://open.example/"));
    }

    [Fact]
    public async Task Fallback_GoesThroughTheProxy_On451()
    {
        var routes = new Routes { Direct = _ => new HttpResponseMessage(HttpStatusCode.UnavailableForLegalReasons) };
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Fallback, Proxy), routes.Create));

        Assert.Equal(HttpRoute.Proxy, await SendAsync(client));
    }

    [Theory]
    [InlineData(HttpRequestError.SecureConnectionError)]
    [InlineData(HttpRequestError.NameResolutionError)]
    public async Task Fallback_GoesThroughTheProxy_OnABrokenHandshakeOrLookup(HttpRequestError error)
    {
        var routes = new Routes { Direct = _ => throw new HttpRequestException(error, "failed") };
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Fallback, Proxy), routes.Create));

        Assert.Equal(HttpRoute.Proxy, await SendAsync(client));
    }

    [Fact]
    public async Task Fallback_GoesThroughTheProxy_WhenTheConnectionTimesOut()
    {
        var routes = new Routes
        {
            Direct = _ => throw new TaskCanceledException("connect timeout", new TimeoutException())
        };
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Fallback, Proxy), routes.Create));

        Assert.Equal(HttpRoute.Proxy, await SendAsync(client));
    }

    [Fact]
    public async Task Fallback_KeepsAnAnswerThatIsNotAboutReaching()
    {
        var routes = new Routes { Direct = _ => new HttpResponseMessage(HttpStatusCode.Forbidden) };
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Fallback, Proxy), routes.Create));

        Assert.Equal(HttpRoute.Direct, await SendAsync(client));
        Assert.Equal(0, routes.RequestsOf(HttpRoute.Proxy));
    }

    [Fact]
    public async Task ARefusedConnection_IsNotTriedThroughTheProxy()
    {
        var routes = new Routes
        {
            Direct = _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused",
                new RouteRefusedException("not allowed"))
        };
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Fallback, Proxy), routes.Create));

        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(client));
        Assert.Equal(0, routes.RequestsOf(HttpRoute.Proxy));
    }

    [Fact]
    public async Task AFailingProxy_IsReported()
    {
        var failures = new List<Socks5Exception>();
        var routes = new Routes
        {
            Proxied = _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "proxy",
                new Socks5Exception(Socks5Failure.AuthenticationFailed, "bad credentials"))
        };
        using var client = new HttpClient(new RoutedHttpHandler(new ProxyRouteOptions(ProxyMode.Always, Proxy),
            routes.Create) { ProxyFailed = (_, failure) => failures.Add(failure) });

        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(client));
        Assert.Equal(Socks5Failure.AuthenticationFailed, Assert.Single(failures).Failure);
    }

    [Fact]
    public async Task ChangedOptions_ApplyToTheNextRequest_WithNewHandlersAndAFreshMemory()
    {
        var time = new FakeTimeProvider();
        var options = new ProxyRouteOptions(ProxyMode.Fallback, Proxy);
        var routes = new Routes { Direct = Unreachable };
        using var client = new HttpClient(new RoutedHttpHandler(() => options, routes.Create, time));

        Assert.Equal(HttpRoute.Proxy, await SendAsync(client));
        var first = routes.Made.ToList();

        routes.Direct = _ => new HttpResponseMessage(HttpStatusCode.OK);
        options = options with { Proxy = new Socks5Proxy("127.0.0.1", 1081) };
        Assert.Equal(HttpRoute.Direct, await SendAsync(client));

        options = options with { Mode = ProxyMode.Off };
        Assert.Equal(HttpRoute.Direct, await SendAsync(client));

        // The handlers of the old options are dropped a minute later, after their requests ended
        Assert.All(first, made => Assert.False(made.Handler.IsDisposed));
        time.Advance(TimeSpan.FromMinutes(2));
        await Task.Delay(100);
        Assert.All(first, made => Assert.True(made.Handler.IsDisposed));
    }

    [Fact]
    public void ACancelledRequest_IsNotUnreachable()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.False(RoutedHttpHandler.IsUnreachable(
            new TaskCanceledException("cancelled", new TimeoutException()), cancelled.Token));
        Assert.False(RoutedHttpHandler.IsUnreachable(new TaskCanceledException("cancelled"), CancellationToken.None));
    }
}
