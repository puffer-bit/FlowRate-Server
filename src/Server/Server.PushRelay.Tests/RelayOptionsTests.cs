using System.ComponentModel.DataAnnotations;
using Server.Networking;
using Xunit;

namespace Server.PushRelay.Tests;

public sealed class RelayOptionsTests
{
    private static List<ValidationResult> Validate(RelayOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, true);
        return results;
    }

    private static RelayOptions Options(string? proxy, ProxyMode mode) =>
        new() { ServiceAccountPath = "key.json", Proxy = proxy, ProxyMode = mode };

    [Fact]
    public void AProxy_SendsFcmRequestsThroughIt()
    {
        var options = Options("socks5://user:secret@127.0.0.1:1080", ProxyMode.Fallback);

        Assert.DoesNotContain(Validate(options), result => result.MemberNames.Contains(nameof(RelayOptions.Proxy)));
        Assert.Equal(new ProxyRouteOptions(ProxyMode.Fallback, new Socks5Proxy("127.0.0.1", 1080, "user", "secret")),
            options.ToRouteOptions());
    }

    [Fact]
    public void WithoutAProxy_FcmRequestsGoStraight()
    {
        Assert.Equal(ProxyRouteOptions.Direct, Options(null, ProxyMode.Off).ToRouteOptions());
        Assert.Equal(ProxyRouteOptions.Direct, Options("socks5://127.0.0.1:1080", ProxyMode.Off).ToRouteOptions());
    }

    [Theory]
    [InlineData("http://127.0.0.1:1080", ProxyMode.Always)]
    [InlineData(null, ProxyMode.Always)]
    public void AWrongProxy_IsRefused(string? proxy, ProxyMode mode)
    {
        Assert.Contains(Validate(Options(proxy, mode)), result => result.MemberNames.Contains(nameof(RelayOptions.Proxy)));
    }
}
