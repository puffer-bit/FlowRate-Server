using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Handlers.Hybrid;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Server.Application.Mappers;
using Server.Application.Tests.Fakes;
using Server.Core.Models.HybridSession;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models;
using Shared.Models.DataTransferObjects;
using Shared.Models.Media;
using Shared.Models.Notifications.SessionInfo;
using Shared.Models.Requests.SessionActions.HybridSession;

namespace Server.Application.Tests.Coordinator;

/// <summary>Viewers 2 and 3 watch the screen of 1; 4 is in the session and does not.</summary>
public sealed class ScreenDrawingTests
{
    private const int SessionId = 7;
    private const int SharerId = 1;
    private const int ViewerId = 2;
    private const int OtherViewerId = 3;
    private const int BystanderId = 4;

    private static readonly OutboundOffer ScreenOffer = new()
    {
        Mid = "31",
        SSRC = 31,
        Codecs = [new OfferedCodec { MimeType = "video/H264", PayloadType = 109, ClockRate = 90000 }]
    };

    private readonly RecordingEventBus _events = new();
    private readonly TestRelations _relations = new();
    private readonly Dictionary<string, List<BaseMessage>> _sent = new();

    private static string ConnectionOf(int userId) => $"connection-{userId}";

    private static async Task JoinAsync(HybridSessionPeerManager manager, int userId)
    {
        Assert.Null((await manager.AddPeerAsync(userId, "epoch", ConnectionOf(userId))).result);
        Assert.Null(await manager.ConnectPeerAsync(userId, FakeSfuGateway.Dtls()));
    }

    private static async Task WatchAsync(HybridSessionPeerManager manager, int userId) =>
        Assert.Null((await manager.SetVideoWatchAsync(userId, SharerId, MediaSourceType.Screen, true)).result);

    private async Task<HybridSessionPeerManager> CreateSharedAsync()
    {
        var model = HybridSessionModel.Create("coordinator", "room", 10, WebRTCEngine.Mediasoup, false);
        model.Id = SessionId;
        var manager = new HybridSessionPeerManager(NullLogger.Instance, _events, model);
        await manager.ChangeGatewayAsync(new FakeSfuGateway());

        foreach (var userId in new[] { SharerId, ViewerId, OtherViewerId, BystanderId })
            await JoinAsync(manager, userId);
        Assert.Null((await manager.StartScreenShareAsync(SharerId, ScreenOffer)).result);
        await WatchAsync(manager, ViewerId);
        await WatchAsync(manager, OtherViewerId);
        return manager;
    }

    private static IEnumerable<string> ReceiversOf(HybridSessionPeerManager manager, int userId) =>
        manager.GetDrawingReceivers(userId, ConnectionOf(userId), SharerId).Order();

    [Fact]
    public async Task ADrawingGoesToWhoSharesAndToTheOtherViewers()
    {
        using var manager = await CreateSharedAsync();
        Assert.Null(await manager.SetScreenDrawingAsync(SharerId, true, []));

        Assert.Equal([ConnectionOf(SharerId), ConnectionOf(OtherViewerId)], ReceiversOf(manager, ViewerId));
        Assert.True(manager.GetAllPeerSnapshots()[SharerId].ToDto().IsScreenDrawingAllowed);
        Assert.Equal(new HybridSessionScreenDrawingChangedEvent(SessionId, SharerId, true),
            Assert.Single(_events.Of<HybridSessionScreenDrawingChangedEvent>()));
    }

    [Fact]
    public async Task OnlyAViewerOnItsOwnConnectionDraws()
    {
        using var manager = await CreateSharedAsync();
        Assert.Empty(ReceiversOf(manager, ViewerId));

        await manager.SetScreenDrawingAsync(SharerId, true, []);

        Assert.Empty(ReceiversOf(manager, BystanderId));
        Assert.Empty(ReceiversOf(manager, SharerId));
        Assert.Empty(manager.GetDrawingReceivers(ViewerId, "another device", SharerId));
        Assert.Empty(manager.GetDrawingReceivers(ViewerId, ConnectionOf(ViewerId), OtherViewerId));

        await manager.SetScreenDrawingAsync(SharerId, false, []);
        Assert.Empty(ReceiversOf(manager, ViewerId));
    }

    [Fact]
    public async Task AForbiddenViewerIsTheOnlyOneToldAndToStop()
    {
        using var manager = await CreateSharedAsync();
        await manager.SetScreenDrawingAsync(SharerId, true, []);

        await manager.SetScreenDrawingAsync(SharerId, true, [ViewerId, 99]);

        Assert.Empty(ReceiversOf(manager, ViewerId));
        // What the others draw it still sees
        Assert.Equal([ConnectionOf(SharerId), ConnectionOf(ViewerId)], ReceiversOf(manager, OtherViewerId));
        Assert.Equal(new HybridSessionScreenDrawingForbiddenEvent(SessionId, ViewerId, SharerId, true, ConnectionOf(ViewerId)),
            Assert.Single(_events.Of<HybridSessionScreenDrawingForbiddenEvent>()));
        Assert.Single(_events.Of<HybridSessionScreenDrawingChangedEvent>());

        await manager.SetScreenDrawingAsync(SharerId, true, [99]);

        Assert.NotEmpty(ReceiversOf(manager, ViewerId));
        Assert.Equal([true, false], _events.Of<HybridSessionScreenDrawingForbiddenEvent>().Select(e => e.IsForbidden));
    }

    [Fact]
    public async Task WhoWasForbiddenBeforeJoiningIsToldOnStartingToWatch()
    {
        using var manager = await CreateSharedAsync();
        await manager.SetScreenDrawingAsync(SharerId, true, [5]);
        Assert.Empty(_events.Of<HybridSessionScreenDrawingForbiddenEvent>());

        await JoinAsync(manager, 5);
        await WatchAsync(manager, 5);

        Assert.Equal(new HybridSessionScreenDrawingForbiddenEvent(SessionId, 5, SharerId, true, ConnectionOf(5)),
            Assert.Single(_events.Of<HybridSessionScreenDrawingForbiddenEvent>()));
        Assert.Empty(ReceiversOf(manager, 5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyARestartOfTheShareKeepsTheDrawing(bool isRestarting)
    {
        using var manager = await CreateSharedAsync();
        await manager.SetScreenDrawingAsync(SharerId, true, [OtherViewerId]);

        await manager.StopScreenShareAsync(SharerId, SharerId, isRestarting);
        Assert.Empty(ReceiversOf(manager, ViewerId));
        await manager.StartScreenShareAsync(SharerId, ScreenOffer);
        await WatchAsync(manager, ViewerId);
        await WatchAsync(manager, OtherViewerId);

        Assert.Equal(isRestarting, ReceiversOf(manager, ViewerId).Any());
        Assert.Empty(ReceiversOf(manager, OtherViewerId));
        Assert.Equal(isRestarting, manager.GetAllPeerSnapshots()[SharerId].IsScreenDrawingAllowed);
    }

    [Fact]
    public async Task AReconnectOfWhoSharesEndsTheDrawing()
    {
        using var manager = await CreateSharedAsync();
        await manager.SetScreenDrawingAsync(SharerId, true, []);

        await JoinAsync(manager, SharerId);

        Assert.False(manager.GetAllPeerSnapshots()[SharerId].IsScreenDrawingAllowed);
    }

    [Fact]
    public async Task WithoutAShareThereIsNothingToDrawOn()
    {
        using var manager = await CreateSharedAsync();

        Assert.Equal(ErrorCode.MediaNotActive, await manager.SetScreenDrawingAsync(ViewerId, true, []));
        Assert.Equal(ErrorCode.PeerNotFound, await manager.SetScreenDrawingAsync(99, true, []));
    }

    [Fact]
    public async Task TheHandlerPassesALineOnWithItsAuthorAndAnswersNobody()
    {
        using var manager = await CreateSharedAsync();
        await manager.SetScreenDrawingAsync(SharerId, true, []);
        var style = new StrokeStyleDTO { Color = "#4FC3F7", Width = 4 };

        await DrawAsync(manager, style);

        Assert.Equal([ConnectionOf(SharerId), ConnectionOf(OtherViewerId)], _sent.Keys.Order());
        var drawn = Assert.IsType<HybridSessionDrawnNotification>(Assert.Single(_sent[ConnectionOf(SharerId)]));
        Assert.Equal((SessionId, SharerId, ViewerId, 17), (drawn.SessionId, drawn.SharerUserId, drawn.UserId, drawn.StrokeId));
        Assert.Equal([5000, 5000, 0], drawn.Points);
        Assert.Equal(style, drawn.Style);
    }

    [Fact]
    public async Task WhoeverIsBlockedByWhoSharesDrawsInVain()
    {
        using var manager = await CreateSharedAsync();
        await manager.SetScreenDrawingAsync(SharerId, true, []);
        _relations.Block(SharerId, ViewerId);

        await DrawAsync(manager);

        Assert.Empty(_sent);
    }

    private async Task DrawAsync(HybridSessionPeerManager manager, StrokeStyleDTO? style = null)
    {
        var session = new Mock<IHybridSession>();
        session.Setup(s => s.PeerManager).Returns(manager);
        var found = session.Object;
        var sessions = new Mock<IHybridSessionManager>();
        sessions.Setup(m => m.TryGetSession(SessionId, out found)).Returns(true);
        var sender = new Mock<IMessageSender>(MockBehavior.Strict);
        sender.Setup(s => s.SendDroppable(It.IsAny<IEnumerable<string>>(), It.IsAny<BaseMessage>()))
            .Callback((IEnumerable<string> connectionIds, BaseMessage message) =>
            {
                foreach (var connectionId in connectionIds)
                    (_sent.TryGetValue(connectionId, out var messages) ? messages : _sent[connectionId] = []).Add(message);
            });

        await new HybridSessionDrawHandler(sessions.Object, _relations, sender.Object).HandleMessage(
            new HybridSessionDrawRequest(SessionId, SharerId, 17, [5000, 5000, 0], style) { SenderId = ViewerId },
            ConnectionOf(ViewerId));
    }

    [Fact]
    public void AConnectionThatIsBehindMissesDroppableMessagesOnly()
    {
        var (slow, quick) = (Connection(isBehind: true), Connection(isBehind: false));
        using var connections = new ConnectionsContext();
        connections.ClientConnections["slow"] = slow.Object;
        connections.ClientConnections["quick"] = quick.Object;
        var serializer = new Mock<IMessageSerializer>();
        serializer.Setup(s => s.Serialize(It.IsAny<BaseMessage>())).Returns([1]);
        using var sender = new MessageSender(connections, serializer.Object, NullLogger.Instance);
        var message = new HybridSessionDrawnNotification(SessionId, SharerId, ViewerId, 1, [1, 1, 0]);

        sender.SendDroppable(["slow", "quick", "gone"], message);
        sender.SendMessageById("slow", message);

        slow.Verify(c => c.SendSerialized(It.IsAny<byte[]>()), Times.Never);
        slow.Verify(c => c.Send(message), Times.Once);
        quick.Verify(c => c.SendSerialized(It.IsAny<byte[]>()), Times.Once);
    }

    private static Mock<IClientConnection> Connection(bool isBehind)
    {
        var connection = new Mock<IClientConnection>();
        connection.SetupGet(c => c.IsBehind).Returns(isBehind);
        return connection;
    }
}
