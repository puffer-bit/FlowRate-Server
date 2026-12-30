using System.Buffers.Binary;
using System.Net;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Api.Grpc;
using Server.Application.Orchestrator;
using Server.Application.Orchestrator.SFUPool.Models;
using Server.Core.Models.Orchestrator;
using Server.Infrastructure.Coordinator.Services.Mediasoup;
using Xunit;

namespace Server.Infrastructure.Tests.Coordinator.Media;

/// <summary>A node restarted between two pings: only its epoch tells, the connection never looked broken.</summary>
public sealed class SfuRestartTests : IAsyncLifetime
{
    private WebApplication _node = null!;
    private MediasoupGateway _gateway = null!;
    private volatile string _epoch = "first";
    private int _pings;
    private int _restarts;
    private int _losses;

    [Fact]
    public async Task ANewEpoch_IsARestart_ToldOnce()
    {
        await StartAsync(pingSeconds: 1);
        await WaitForPingsAsync(2);
        Assert.Equal(0, _restarts);

        _epoch = "second";
        await WaitForPingsAsync(3);

        Assert.Equal(1, _restarts);
        Assert.Equal(0, _losses);
    }

    [Fact]
    public async Task ANodeWithoutAnEpoch_IsNeverTakenForRestarted()
    {
        _epoch = "";
        await StartAsync(pingSeconds: 1);

        await WaitForPingsAsync(3);

        Assert.Equal(0, _restarts);
    }

    [Fact]
    public async Task AnUnknownSession_ChecksTheEpochAtOnce()
    {
        // The next regular ping is far beyond the end of the test
        await StartAsync(pingSeconds: 60);
        _epoch = "second";

        await _gateway.CreatePeerTransport(1, 1, "client-epoch");

        await WaitUntilAsync(() => Volatile.Read(ref _restarts) == 1);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _gateway.Disconnect();
        await _node.DisposeAsync();
    }

    private async Task StartAsync(int pingSeconds)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http2));
        _node = builder.Build();
        _node.Run(AnswerAsync);
        await _node.StartAsync();

        var address = _node.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var context = new Mock<IOrchestratorInstanceContext>();
        context.SetupGet(c => c.SfuConnection).Returns(new SfuConnectionSettings { PingIntervalSeconds = pingSeconds });
        _gateway = new MediasoupGateway(NullLogger.Instance,
            new SFUNodeModel("node", new SFUEndpoint("127.0.0.1", (ushort)new Uri(address).Port), new SFUCredentials("", "")),
            context.Object);
        _gateway.Restarted += () =>
        {
            Interlocked.Increment(ref _restarts);
            return Task.CompletedTask;
        };
        _gateway.ConnectionLost += () =>
        {
            Interlocked.Increment(ref _losses);
            return Task.CompletedTask;
        };

        await _gateway.Connect();
        await WaitUntilAsync(() => _gateway.IsConnected);
    }

    private async Task AnswerAsync(HttpContext context)
    {
        IMessage message;
        if (context.Request.Path.Value!.EndsWith("/Ping", StringComparison.Ordinal))
        {
            message = new PingResponse { Epoch = _epoch };
            Interlocked.Increment(ref _pings);
        }
        else
        {
            message = new CreateTransportResponse
            {
                Status = ProtoSFUResultStatus.NotFound, ErrorMessage = "Session not found"
            };
        }

        var payload = message.ToByteArray();
        var frame = new byte[5 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), payload.Length);
        payload.CopyTo(frame.AsSpan(5));
        context.Response.ContentType = "application/grpc";
        await context.Response.Body.WriteAsync(frame);
        context.Response.AppendTrailer("grpc-status", "0");
    }

    /// <summary>Waits for that many more pings, so that the ones before the last are surely handled.</summary>
    private Task WaitForPingsAsync(int count)
    {
        var target = Volatile.Read(ref _pings) + count;
        return WaitUntilAsync(() => Volatile.Read(ref _pings) >= target);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(20, timeout.Token);
    }
}
