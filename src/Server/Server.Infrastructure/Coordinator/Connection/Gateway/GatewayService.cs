using System.Collections.Concurrent;
using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Server.Infrastructure.Coordinator.Connection.Gateway.Kestrel;
using Server.Infrastructure.Coordinator.Media;
using Server.Infrastructure.Coordinator.Push;
using Server.Infrastructure.Coordinator.WebClient;
using Server.Infrastructure.Security;
using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Connections.RateLimiting;
using Shared.Protocol;

namespace Server.Infrastructure.Coordinator.Connection.Gateway;

public class GatewayService : IGatewayService
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    public bool IsGatewayReady { get; private set; }
    public Func<string, Task<string?>>? CheckAddress { get; set; }

    private WebApplication? _app;
    private CancellationTokenSource? _stopping;
    private readonly ConcurrentDictionary<string, int> _connectionsPerIp = new();

    private readonly string _ip;
    private readonly int _port;

    private readonly ILogger _logger;
    private readonly IMessageParser _parser;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ITlsCertificateSelector _certificates;
    private readonly string _coordinatorInstanceId;
    private readonly IMediaHttpEndpoints? _mediaEndpoints;
    private readonly IPushHttpEndpoints? _pushEndpoints;
    private readonly IWebClientHttpEndpoints? _webClient;
    private readonly RequestRateLimits _rateLimits;

    public GatewayService(ILogger logger,
        JsonSerializerOptions jsonOptions,
        IMessageParser parser,
        ITlsCertificateSelector certificates,
        string coordinatorInstanceId, string ip, int port,
        IMediaHttpEndpoints? mediaEndpoints = null,
        RequestRateLimits? rateLimits = null,
        IPushHttpEndpoints? pushEndpoints = null,
        IWebClientHttpEndpoints? webClient = null)
    {
        _webClient = webClient;
        _rateLimits = rateLimits ?? RequestRateLimits.Default;
        _mediaEndpoints = mediaEndpoints;
        _pushEndpoints = pushEndpoints;
        _ip = ip;
        _port = port;
        _logger = logger;
        _parser = parser;
        _jsonOptions = jsonOptions;
        _certificates = certificates;
        _coordinatorInstanceId = coordinatorInstanceId;
    }

    // The response headers the browser client reads: tus uploads, ranged downloads, the ban reason
    private static readonly string[] BrowserExposedHeaders =
    [
        "Location", "Upload-Offset", "Upload-Length", "Upload-Expires", "Upload-Metadata",
        "Tus-Resumable", "Tus-Version", "Tus-Extension", "Tus-Max-Size",
        "Content-Range", "Accept-Ranges", "Content-Disposition", "FlowRate-Ban-Reason"
    ];

    public async Task StartAsync(IMessageRouter messageRouter)
    {
        if (!IPAddress.TryParse(_ip, out var address))
            throw new InvalidOperationException($"Coordinator listen IP '{_ip}' is not a valid IP address.");
        if (_port is <= 0 or > 65535)
            throw new InvalidOperationException($"Coordinator port {_port} is out of range.");
        if (_app != null)
            throw new InvalidOperationException("The gateway is already running.");

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Services.AddLogging();
        builder.Services.AddRouting();
        // The browser client is served from another origin. Media and push use a Bearer token, not cookies,
        // so any origin may call them; the WebSocket is not subject to CORS
        builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
            .AllowAnyOrigin()
            .AllowAnyMethod()
            .AllowAnyHeader()
            .WithExposedHeaders(BrowserExposedHeaders)));
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            // Asked at every handshake, so a new certificate from the panel or a renewal applies to new connections
            // without a restart
            kestrel.Listen(address, _port, listen => listen.UseHttps(_certificates, _coordinatorInstanceId,
                SslProtocols.Tls12 | SslProtocols.Tls13));
        });

        var app = builder.Build();
        var stopping = new CancellationTokenSource();

        // First, so that preflight requests and refusals reach the browser too
        app.UseCors();
        app.Use(async (context, next) =>
        {
            var ip = Server.Core.Models.Moderation.Ban.NormalizeAddress(context.Connection.RemoteIpAddress?.ToString()) ?? "";
            if (CheckAddress != null && await CheckAddress(ip) is { } reason)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.Headers["FlowRate-Ban-Reason"] = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(reason));
                await context.Response.WriteAsJsonAsync(new { reason });
                return;
            }
            await next(context);
        });
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero });
        _mediaEndpoints?.Map(app);
        _pushEndpoints?.Map(app);
        _webClient?.Map(app);
        app.MapFallback(context => HandleConnectionAsync(context, messageRouter, stopping.Token));

        try
        {
            await app.StartAsync();
        }
        catch (Exception ex)
        {
            stopping.Dispose();
            await app.DisposeAsync();
            throw new InvalidOperationException(
                $"Coordinator gateway could not listen on {_ip}:{_port}: {ex.GetBaseException().Message}", ex);
        }

        _app = app;
        _stopping = stopping;
        IsGatewayReady = true;
        _logger.LogInformation("WebSocket server listening on IP:{Ip} and Port:{Port}.", _ip, _port);
    }

    private async Task HandleConnectionAsync(HttpContext context, IMessageRouter messageRouter, CancellationToken stopping)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            // The address of the server opened in a browser leads to the browser client, when it serves one
            if (_webClient is { IsEnabled: true } && HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/")
            {
                context.Response.Redirect(WebClientHttpEndpoints.Path + "/");
                return;
            }

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var remoteAddress = context.Connection.RemoteIpAddress;
        if (remoteAddress is { IsIPv4MappedToIPv6: true })
            remoteAddress = remoteAddress.MapToIPv4();
        var ip = remoteAddress?.ToString() ?? string.Empty;

        // A browser cannot set headers on a WebSocket: it names the version in the query
        var clientVersion = context.Request.Headers[ProtocolVersion.Header].ToString();
        if (clientVersion.Length == 0)
            clientVersion = context.Request.Query[ProtocolVersion.Header].ToString();
        if (!ProtocolVersion.IsSupported(clientVersion))
        {
            _logger.LogInformation("Rejected a connection from {Ip}: protocol version '{ClientVersion}' is outside {MinVersion}..{Version}.",
                ip, clientVersion, ProtocolVersion.MinSupported, ProtocolVersion.Current);
            context.Response.Headers[ProtocolVersion.Header] = ProtocolVersion.Format(ProtocolVersion.Current);
            context.Response.Headers[ProtocolVersion.MinHeader] = ProtocolVersion.Format(ProtocolVersion.MinSupported);
            context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
            return;
        }

        var maxConnectionsPerIp = _rateLimits.MaxConnectionsPerIp;
        if (_connectionsPerIp.AddOrUpdate(ip, 1, (_, count) => count + 1) > maxConnectionsPerIp)
        {
            ReleaseConnectionSlot(ip);
            _logger.LogWarning("Rejected a connection from {Ip}: more than {Limit} open connections.", ip, maxConnectionsPerIp);
            GatewayMetrics.RejectedConnections.Add(1);
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            return;
        }

        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            GatewayMetrics.AcceptedConnections.Add(1);
            GatewayMetrics.OpenConnections.Add(1);

            var gateway = new KestrelCoordinatorInstanceGateway(
                socket,
                ip,
                _logger,
                messageRouter,
                _parser,
                _jsonOptions);

            try
            {
                await gateway.RunAsync(stopping);
            }
            finally
            {
                GatewayMetrics.OpenConnections.Add(-1);
            }
            if (socket.State != System.Net.WebSockets.WebSocketState.Closed)
                context.Abort();
        }
        finally
        {
            ReleaseConnectionSlot(ip);
        }
    }

    private void ReleaseConnectionSlot(string ip)
    {
        while (_connectionsPerIp.TryGetValue(ip, out var count))
        {
            if (count <= 1)
            {
                if (_connectionsPerIp.TryRemove(new KeyValuePair<string, int>(ip, count)))
                    return;
            }
            else if (_connectionsPerIp.TryUpdate(ip, count - 1, count))
            {
                return;
            }
        }
    }

    public async Task StopAsync()
    {
        var app = _app;
        if (app == null)
            return;

        _app = null;
        IsGatewayReady = false;

        _stopping?.Cancel();
        try
        {
            using var timeout = new CancellationTokenSource(StopTimeout);
            await app.StopAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("WebSocket server on IP:{Ip} and Port:{Port} did not stop in time.", _ip, _port);
        }
        finally
        {
            await app.DisposeAsync();
            _stopping?.Dispose();
            _stopping = null;
        }

        _logger.LogInformation("WebSocket server on IP:{Ip} and Port:{Port} stopped.", _ip, _port);
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
    }
}
