using System.Net;
using System.Text;
using Server.Networking;
using Xunit;

namespace Server.Infrastructure.Tests.Networking;

public class Socks5ClientTests
{
    private static async Task<string> GetThroughAsync(Stream tunnel, string host)
    {
        await tunnel.WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n"));
        using var reader = new StreamReader(tunnel);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public async Task ATunnelToAnAddress_AsksTheProxyForThatAddress()
    {
        await using var web = new FakeHttpServer("text/plain", "hello");
        await using var proxy = new FakeSocks5Server(web.EndPoint);

        await using var tunnel = await Socks5Client.ConnectAsync(new Socks5Proxy("127.0.0.1", proxy.Port),
            IPAddress.Parse("203.0.113.7"), 443);
        var answer = await GetThroughAsync(tunnel, "example.com");

        Assert.EndsWith("hello", answer);
        Assert.Equal(("203.0.113.7", false, 443), Assert.Single(proxy.Requests));
    }

    [Fact]
    public async Task ATunnelToAHostName_LetsTheProxyLookItUp()
    {
        await using var web = new FakeHttpServer("text/plain", "hello");
        await using var proxy = new FakeSocks5Server(web.EndPoint);

        await using var tunnel = await Socks5Client.ConnectAsync(new Socks5Proxy("127.0.0.1", proxy.Port),
            "www.example.com", 80);
        await GetThroughAsync(tunnel, "www.example.com");

        Assert.Equal(("www.example.com", true, 80), Assert.Single(proxy.Requests));
    }

    [Fact]
    public async Task Credentials_AreSentWhenTheProxyWantsThem()
    {
        await using var web = new FakeHttpServer("text/plain", "hello");
        await using var proxy = new FakeSocks5Server(web.EndPoint) { Credentials = ("user", "пароль") };

        await using var tunnel = await Socks5Client.ConnectAsync(new Socks5Proxy("127.0.0.1", proxy.Port, "user", "пароль"),
            "example.com", 80);

        Assert.EndsWith("hello", await GetThroughAsync(tunnel, "example.com"));
    }

    [Theory]
    [InlineData(null, null, Socks5Failure.AuthenticationRequired)]
    [InlineData("user", "wrong", Socks5Failure.AuthenticationFailed)]
    public async Task MissingOrWrongCredentials_AreAFaultOfTheProxy(string? username, string? password,
        Socks5Failure failure)
    {
        await using var proxy = new FakeSocks5Server(new IPEndPoint(IPAddress.Loopback, 9)) { Credentials = ("user", "right") };

        var exception = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new Socks5Proxy("127.0.0.1", proxy.Port, username, password), "example.com", 80));

        Assert.Equal(failure, exception.Failure);
        Assert.True(exception.IsProxyFault);
        Assert.Empty(proxy.Requests);
    }

    [Fact]
    public async Task ARefusedConnect_IsNotAFaultOfTheProxy()
    {
        await using var proxy = new FakeSocks5Server();

        var exception = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new Socks5Proxy("127.0.0.1", proxy.Port), "example.com", 80));

        Assert.Equal(Socks5Failure.ConnectRefused, exception.Failure);
        Assert.Equal((byte)4, exception.ReplyCode);
        Assert.False(exception.IsProxyFault);
    }

    [Fact]
    public async Task AProxyThatIsDown_CannotBeReached()
    {
        var exception = await Assert.ThrowsAsync<Socks5Exception>(() =>
            Socks5Client.ConnectAsync(new Socks5Proxy("127.0.0.1", 1), "example.com", 80));

        Assert.Equal(Socks5Failure.ProxyUnreachable, exception.Failure);
        Assert.DoesNotContain("secret", exception.Message);
    }

    [Theory]
    [InlineData("socks5://127.0.0.1:1080", "127.0.0.1", 1080, null, null)]
    [InlineData("socks5h://user:p%40ss@proxy.local:9050", "proxy.local", 9050, "user", "p@ss")]
    public void AProxyUrl_IsRead(string url, string host, int port, string? username, string? password)
    {
        Assert.True(Socks5Proxy.TryParse(url, out var proxy, out _));
        Assert.Equal(new Socks5Proxy(host, port, username, password), proxy);
    }

    [Theory]
    [InlineData("http://127.0.0.1:1080")]
    [InlineData("socks5://127.0.0.1")]
    [InlineData("socks5://127.0.0.1:1080/path")]
    [InlineData("socks5://user@127.0.0.1:1080")]
    [InlineData("")]
    public void AWrongProxyUrl_IsRefused(string url)
    {
        Assert.False(Socks5Proxy.TryParse(url, out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void ThePassword_StaysOutOfTheText()
    {
        Assert.Equal("socks5://h:1", new Socks5Proxy("h", 1, "u", "secret").ToString());
    }
}
