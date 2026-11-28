using Microsoft.Extensions.Logging.Abstractions;
using Server.Application.Abstractions.Push;
using Server.Core.Models.Coordinator.Settings;
using Server.Infrastructure.Coordinator.LinkPreviews;
using Server.Infrastructure.Networking;
using Server.Infrastructure.Options;
using Server.Infrastructure.Push;
using Server.Networking;
using Server.Push;
using Shared.Enums;
using Xunit;

namespace Server.Infrastructure.Tests.Networking;

/// <summary>Link previews and pushes through a SOCKS5 proxy on loopback, which stands a local server in for any host.</summary>
public class ProxiedServicesTests
{
    private const string Page = """<html><head><meta property="og:title" content="Through the proxy"></head></html>""";

    private static CoordinatorProxySettings Settings(int port, ProxyRoute route, bool remoteDns = false) =>
        new("127.0.0.1", port, null, null, remoteDns, linkPreviews: route, pushFcm: route, pushRelay: route);

    [Fact]
    public async Task APreview_GoesThroughTheProxy_WhichLooksUpTheHost_WithRemoteDns()
    {
        await using var web = new FakeHttpServer("text/html", Page);
        await using var proxy = new FakeSocks5Server(web.EndPoint);
        var options = Settings(proxy.Port, ProxyRoute.Always, remoteDns: true).ToRouteOptions(ProxyService.LinkPreviews);
        using var fetcher = new LinkPreviewFetcher(NullLogger.Instance, () => options);

        var preview = await fetcher.FetchAsync(new Uri("http://preview.example/"));

        Assert.Equal("Through the proxy", preview?.Title);
        Assert.Equal(("preview.example", true, 80), Assert.Single(proxy.Requests));
    }

    [Fact]
    public async Task APrivateAddress_IsNotFetchedThroughTheProxyEither()
    {
        await using var web = new FakeHttpServer("text/html", Page);
        await using var proxy = new FakeSocks5Server(web.EndPoint);
        var options = Settings(proxy.Port, ProxyRoute.Always).ToRouteOptions(ProxyService.LinkPreviews);
        using var fetcher = new LinkPreviewFetcher(NullLogger.Instance, () => options);

        Assert.Null(await fetcher.FetchAsync(new Uri("http://127.0.0.1/")));
        Assert.Null(await fetcher.FetchAsync(new Uri("http://192.168.1.1/")));
        Assert.Empty(proxy.Requests);
    }

    [Fact]
    public async Task APrivateAddressLiteral_IsRefusedWithRemoteDnsToo()
    {
        await using var web = new FakeHttpServer("text/html", Page);
        await using var proxy = new FakeSocks5Server(web.EndPoint);
        var options = Settings(proxy.Port, ProxyRoute.Always, remoteDns: true).ToRouteOptions(ProxyService.LinkPreviews);
        using var fetcher = new LinkPreviewFetcher(NullLogger.Instance, () => options);

        Assert.Null(await fetcher.FetchAsync(new Uri("http://10.0.0.1/")));
        Assert.Empty(proxy.Requests);
    }

    [Fact]
    public async Task ACheck_TellsTheRouteAndWhatCameBack()
    {
        await using var web = new FakeHttpServer("text/html", Page);
        await using var proxy = new FakeSocks5Server(web.EndPoint);
        var options = Settings(proxy.Port, ProxyRoute.Always, remoteDns: true).ToRouteOptions(ProxyService.LinkPreviews);
        using var fetcher = new LinkPreviewFetcher(NullLogger.Instance, () => options);

        var result = await fetcher.CheckAsync(new Uri("http://preview.example/"));

        Assert.True(result.Success, result.Error);
        Assert.Equal(HttpRoute.Proxy, result.Route);
        Assert.Equal("Through the proxy", result.Detail);
    }

    [Fact]
    public async Task ACheck_TellsWhyTheProxyFailed()
    {
        await using var proxy = new FakeSocks5Server { Credentials = ("user", "right") };
        var options = new CoordinatorProxySettings("127.0.0.1", proxy.Port, "user", "wrong", true,
            linkPreviews: ProxyRoute.Always).ToRouteOptions(ProxyService.LinkPreviews);
        using var fetcher = new LinkPreviewFetcher(NullLogger.Instance, () => options);

        var result = await fetcher.CheckAsync(new Uri("http://preview.example/"));

        Assert.False(result.Success);
        Assert.Equal(HttpRoute.Proxy, result.Route);
        Assert.Contains("did not accept the username and password", result.Error);
    }

    [Fact]
    public async Task RelayPushes_GoThroughTheProxyOfTheCoordinator_ByHostName()
    {
        await using var relay = new FakeHttpServer("application/json", "{}");
        await using var proxy = new FakeSocks5Server(relay.EndPoint);
        var factory = new PushSenderFactory(new PushOptions { RelayUrl = "http://relay.example:8080" });
        var settings = Settings(proxy.Port, ProxyRoute.Always);

        var sender = factory.Create(() => settings);
        var result = await sender.SendAsync(new PushMessage("token", PushPlatform.Android, "key", "payload"));

        Assert.Equal(PushTransport.Relay, factory.Transport);
        Assert.Equal(PushSendStatus.Delivered, result.Status);
        Assert.Equal(("relay.example", true, 8080), Assert.Single(proxy.Requests));
        Assert.StartsWith($"POST {RelayContract.PushPath} ", Assert.Single(relay.Requests));
        (sender as IDisposable)?.Dispose();
    }

    [Fact]
    public async Task RelayPushes_GoStraight_WhenOnlyFcmGoesThroughTheProxy()
    {
        await using var relay = new FakeHttpServer("application/json", "{}");
        await using var proxy = new FakeSocks5Server(relay.EndPoint);
        var factory = new PushSenderFactory(new PushOptions { RelayUrl = $"http://127.0.0.1:{relay.EndPoint.Port}" });
        var settings = new CoordinatorProxySettings("127.0.0.1", proxy.Port, null, null, pushFcm: ProxyRoute.Always);

        using var sender = (IDisposable)factory.Create(() => settings);
        var result = await ((IPushSender)sender).SendAsync(new PushMessage("token", PushPlatform.Android, "key", "payload"));

        Assert.Equal(PushSendStatus.Delivered, result.Status);
        Assert.Empty(proxy.Requests);
    }

    [Fact]
    public void WithoutAPushConfiguration_TheSenderIsDisabled()
    {
        var factory = new PushSenderFactory(new PushOptions());

        Assert.Equal(PushTransport.None, factory.Transport);
        Assert.False(factory.Create(() => CoordinatorProxySettings.Disabled).IsEnabled);
    }

    [Fact]
    public void Settings_GiveEachServiceItsRoute()
    {
        var settings = new CoordinatorProxySettings("proxy.local", 1080, "u", "p", remoteDns: true,
            linkPreviews: ProxyRoute.Fallback, pushFcm: ProxyRoute.Always);

        Assert.Equal(new ProxyRouteOptions(ProxyMode.Fallback, new Socks5Proxy("proxy.local", 1080, "u", "p"), true),
            settings.ToRouteOptions(ProxyService.LinkPreviews));
        // Pushes always send host names; the setting is of previews
        Assert.Equal(new ProxyRouteOptions(ProxyMode.Always, new Socks5Proxy("proxy.local", 1080, "u", "p")),
            settings.ToRouteOptions(ProxyService.PushFcm));
        Assert.Equal(ProxyRouteOptions.Direct, settings.ToRouteOptions(ProxyService.PushRelay));
        Assert.Equal(ProxyRouteOptions.Direct,
            CoordinatorProxySettings.Disabled.ToRouteOptions(ProxyService.LinkPreviews));
    }
}
