using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Server.Application.Coordinator.Messaging;
using Server.Infrastructure.Coordinator.Connection.Gateway;
using Server.Infrastructure.Coordinator.Services;
using Server.Infrastructure.Coordinator.WebClient;
using Server.Infrastructure.Options;
using Server.Infrastructure.Security;
using Server.Infrastructure.Tests.Coordinator.Connection.Gateway;
using Shared.Serialization;
using Xunit;

namespace Server.Infrastructure.Tests.Coordinator.WebClient;

public sealed class WebClientEndpointsTests : IDisposable
{
    private readonly string _certificatePath = Path.GetTempFileName();
    private readonly string _keyPath = Path.GetTempFileName();
    private readonly string _site = Directory.CreateTempSubdirectory("flowrate-web-client").FullName;
    private readonly GatewayService _gateway;
    private readonly HttpClient _http;
    private readonly int _port;
    private bool _isTurnedOn = true;

    public WebClientEndpointsTests()
    {
        using (var rsa = RSA.Create(2048))
        {
            var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
            File.WriteAllText(_certificatePath, certificate.ExportCertificatePem());
            File.WriteAllText(_keyPath, rsa.ExportPkcs8PrivateKeyPem());
        }

        File.WriteAllText(Path.Combine(_site, "index.html"), "<html></html>");
        File.WriteAllText(Path.Combine(_site, "version.json"), """{"version":"0.8.2"}""");
        Directory.CreateDirectory(Path.Combine(_site, "_framework"));
        File.WriteAllBytes(Path.Combine(_site, "_framework", "dotnet.native.wasm"), [0, 97, 115, 109]);
        File.WriteAllBytes(Path.Combine(_site, "_framework", "dotnet.native.wasm.br"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(_site)!, "secret.txt"), "outside");

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var json = ProtocolJsonContext.Default.Options;
        _gateway = new GatewayService(NullLogger.Instance, json, new MessageParser(NullLogger.Instance, json),
            new ServerCertificate(
                Microsoft.Extensions.Options.Options.Create(new CertificateOptions { Path = _certificatePath, KeyPath = _keyPath }),
                Microsoft.Extensions.Options.Options.Create(new StorageOptions()),
                NullLogger<ServerCertificate>.Instance),
            "coordinator", "127.0.0.1", _port,
            webClient: new WebClientHttpEndpoints(new WebClientFiles(_site), () => _isTurnedOn, () => _port));
        _gateway.StartAsync(new FakeRouter()).GetAwaiter().GetResult();

        _http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None
        })
        {
            BaseAddress = new Uri($"https://127.0.0.1:{_port}")
        };
    }

    public void Dispose()
    {
        _http.Dispose();
        _gateway.Dispose();
        File.Delete(_certificatePath);
        File.Delete(_keyPath);
        File.Delete(Path.Combine(Path.GetDirectoryName(_site)!, "secret.txt"));
        Directory.Delete(_site, recursive: true);
    }

    [Fact]
    public async Task ServesThePageAtTheFolder()
    {
        using var response = await _http.GetAsync("/app/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("<html></html>", await response.Content.ReadAsStringAsync());
        Assert.Equal("no-cache", response.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/app")]
    public async Task RedirectsToTheFolder(string path)
    {
        using var response = await _http.GetAsync(path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/app/", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task SendsTheBrotliCopyWhenTheBrowserTakesIt()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/app/_framework/dotnet.native.wasm");
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
        using var response = await _http.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/wasm", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(["br"], response.Content.Headers.ContentEncoding);
        Assert.Equal([1, 2, 3], await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task SendsTheFileAsItIsOtherwise()
    {
        using var response = await _http.GetAsync("/app/_framework/dotnet.native.wasm");

        Assert.Empty(response.Content.Headers.ContentEncoding);
        Assert.Equal([0, 97, 115, 109], await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task TellsThePageItsServer()
    {
        using var response = await _http.GetAsync("/app/server.json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal("127.0.0.1", document.RootElement.GetProperty("host").GetString());
        Assert.Equal(_port, document.RootElement.GetProperty("port").GetInt32());
    }

    [Theory]
    [InlineData("/app/")]
    [InlineData("/app/server.json")]
    [InlineData("/app/_framework/dotnet.native.wasm")]
    public async Task IsNotThereWhenTurnedOff(string path)
    {
        _isTurnedOn = false;

        using var response = await _http.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task RootIsNoRedirectWhenTurnedOff()
    {
        _isTurnedOn = false;

        using var response = await _http.GetAsync("/");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/app/../secret.txt")]
    [InlineData("/app/%2e%2e/secret.txt")]
    [InlineData("/app/missing.js")]
    public async Task ServesNothingOutsideTheClient(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        using var response = await _http.SendAsync(request);

        // The path is cleaned before it is routed, so a way out lands outside /app and gets no file either
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("outside", await response.Content.ReadAsStringAsync());
    }
}
