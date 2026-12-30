using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Server.Application.Abstractions.Factories;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Events;
using Server.Application.Coordinator.Handlers.Hybrid;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Server.Application.Coordinator.Users;
using Server.Application.Orchestrator.SFUPool;
using Server.Application.Tests.Fakes;
using Server.Core.Models.HybridSession;
using Shared.Enums;
using Shared.Enums.WebRTC;
using Shared.Models;
using Shared.Models.Media;
using Shared.Models.Requests.SessionActions.Generic;
using Shared.Models.Requests.SessionActions.HybridSession;
using Shared.Models.Responses;
using Shared.Models.Responses.SessionActions.HybridSession;

namespace Server.Application.Tests.Coordinator;

/// <summary>The place in voice outlives a lost connection, for the client it was of and for a while only.</summary>
public class HybridSessionResumeTests : IDisposable
{
    private const int UserId = 1;
    private const int OtherId = 2;
    private const int RoomId = 7;
    private const int HallId = 8;
    private const string Epoch = "0f8fad5bd9cb469fa16570867728950e";
    private static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(60);
    private static readonly Guid Phone = Guid.NewGuid();
    private static readonly Guid Desktop = Guid.NewGuid();

    private readonly RecordingEventBus _events = new();
    private readonly FakeSfuGateway _gateway = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly ConnectionsContext _connections = new();
    private readonly Dictionary<int, HybridSessionPeerManager> _peers = new();
    private readonly List<(string ConnectionId, BaseMessage Message)> _sent = [];
    private readonly Mock<IMessageSender> _sender = new();
    private readonly HybridSessionManager _manager;

    public HybridSessionResumeTests()
    {
        var repository = new Mock<IVideoSessionRepository>();
        repository.Setup(r => r.GetByCoordinatorIdAsync("coordinator", It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new HybridSessionModel(RoomId, "coordinator", "room", 10, WebRTCEngine.Mediasoup),
                new HybridSessionModel(HallId, "coordinator", "hall", 10, WebRTCEngine.Mediasoup)
            ]);
        var factory = new Mock<IVideoSessionFactory>();
        factory.Setup(f => f.CreateHybridSession(It.IsAny<HybridSessionModel>(), It.IsAny<ICoordinatorEventBus>(),
                It.IsAny<ISFUNodeSelector>()))
            .Returns((HybridSessionModel model, ICoordinatorEventBus _, ISFUNodeSelector _) =>
            {
                var peers = new HybridSessionPeerManager(NullLogger.Instance, _events, model, _time);
                peers.ChangeGatewayAsync(_gateway).GetAwaiter().GetResult();
                _peers[model.Id] = peers;
                return Mock.Of<IHybridSession>(s => s.Model == model && s.PeerManager == peers);
            });
        _sender.Setup(s => s.SendMessageById(It.IsAny<string>(), It.IsAny<BaseMessage>()))
            .Callback((string id, BaseMessage message) => _sent.Add((id, message)));

        _manager = new HybridSessionManager(NullLogger.Instance, _events, factory.Object, Mock.Of<ISFUNodeSelector>(),
            repository.Object, Mock.Of<IChatSessionManager>(), Mock.Of<IUserManager>(), _sender.Object, _connections,
            _time, _ => Task.CompletedTask, "coordinator");
        _manager.LoadAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _manager.Dispose();

    private HybridSessionPeerManager Room => _peers[RoomId];

    private void Connect(string connectionId, Guid? device) => _connections.ClientConnections[connectionId] =
        Mock.Of<IClientConnection>(c => c.ConnectionId == connectionId && c.UserSessionId == device);

    private async Task JoinAsync(int userId, string connectionId, Guid? device, bool isResumable = true)
    {
        Connect(connectionId, device);
        Assert.Null((await _manager.JoinPeerAsync(RoomId, userId, Epoch, connectionId,
            new PeerJoinOptions(IsResumable: isResumable))).result);
        Assert.Null(await Room.ConnectPeerAsync(userId, FakeSfuGateway.Dtls()));
    }

    private static OutboundOffer Voice(uint ssrc) => new()
    {
        Mid = "0",
        SSRC = ssrc,
        Codecs = [new OfferedCodec { MimeType = "audio/opus", PayloadType = 111, ClockRate = 48000, Channels = 2 }]
    };

    private Task<bool> LoseAsync(string connectionId = "old", int userId = UserId)
    {
        _connections.ClientConnections.TryRemove(connectionId, out _);
        return _manager.HoldConnectionAsync(userId, connectionId, "192.0.2.1", KeepFor);
    }

    private async Task<(ErrorCode? Error, ResumedPeer? Resumed)> ResumeAsync(string connectionId = "new",
        Guid? device = null, string epoch = Epoch, int userId = UserId)
    {
        Connect(connectionId, device ?? Phone);
        ResumedPeer? resumed = null;
        var error = await _manager.ResumePeerAsync(RoomId, userId, epoch, connectionId, peer => resumed = peer);
        return (error, resumed);
    }

    /// <summary>The time moves in steps: a delay after another starts only once the first has ended.</summary>
    private async Task PassAsync(TimeSpan time)
    {
        for (var passed = TimeSpan.Zero; passed < time; passed += TimeSpan.FromSeconds(1))
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5);
        }
    }

    private bool[] ReconnectingTold => _events.Of<HybridSessionPeerStateChangedEvent>()
        .Where(e => e.UserId == UserId).Skip(1).Select(e => e.IsReconnecting).ToArray();

    [Fact]
    public async Task Return_GivesBackTheSameMedia_WithoutTouchingTheSfu()
    {
        await JoinAsync(OtherId, "other", Desktop);
        await JoinAsync(UserId, "old", Phone);
        var (_, own) = await Room.StartVoiceShareAsync(UserId, Voice(11));
        await Room.StartVoiceShareAsync(OtherId, Voice(21));
        await Room.SetMicrophoneMutedAsync(UserId, UserId, false);
        Assert.True(await LoseAsync());
        var calls = _gateway.Calls.Count;

        var (error, resumed) = await ResumeAsync();

        Assert.Null(error);
        Assert.Equal(calls, _gateway.Calls.Count);
        Assert.Equal(own!.Id, Assert.Single(resumed!.Outbounds).Id);
        Assert.Equal(OtherId, Assert.Single(resumed.Inbounds).UserId);
        Assert.Equal([UserId, OtherId], resumed.Peers.Keys.Order());
        Assert.False(resumed.Peers[UserId].IsMicrophoneMuted);
        Assert.True(Room.IsPeerOf(UserId, "new"));
        Assert.False(Room.IsHeld(UserId));
        Assert.Empty(_events.Of<HybridSessionPeerLeftEvent>());
    }

    [Fact]
    public async Task Return_FindsTheVoiceThatStartedMeanwhile()
    {
        await JoinAsync(OtherId, "other", Desktop);
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();
        await Room.StartVoiceShareAsync(OtherId, Voice(21));

        var (_, resumed) = await ResumeAsync();

        Assert.Equal(OtherId, Assert.Single(resumed!.Inbounds).UserId);
    }

    [Fact]
    public async Task ShortLoss_IsNotShown_AndALongerOneIsUntilTheReturn()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();
        await PassAsync(TimeSpan.FromSeconds(1));
        Assert.Null((await ResumeAsync()).Error);
        await PassAsync(TimeSpan.FromSeconds(3));
        Assert.Empty(ReconnectingTold);

        await LoseAsync("new");
        await PassAsync(TimeSpan.FromSeconds(3));
        Assert.Equal([true], ReconnectingTold);
        Assert.True(Room.GetAllPeerSnapshots()[UserId].IsReconnecting);

        var (_, resumed) = await ResumeAsync("newer");
        Assert.Equal([true, false], ReconnectingTold);
        Assert.False(resumed!.Peers[UserId].IsReconnecting);
    }

    [Fact]
    public async Task NoReturnInTime_EndsThePlace()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();

        await PassAsync(KeepFor - TimeSpan.FromSeconds(1));
        Assert.True(Room.HasPeer(UserId));
        await PassAsync(TimeSpan.FromSeconds(2));

        Assert.False(Room.HasPeer(UserId));
        Assert.Single(_events.Of<HybridSessionPeerLeftEvent>());
        Assert.Equal(1, _gateway.CallCount("ClosePeerTransport"));
        Assert.Equal(ErrorCode.Conflict, (await ResumeAsync()).Error);
    }

    [Fact]
    public async Task SecondLoss_IsKeptForItsOwnTime()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();
        await PassAsync(TimeSpan.FromSeconds(40));
        await ResumeAsync();
        await LoseAsync("new");

        await PassAsync(TimeSpan.FromSeconds(40));
        Assert.True(Room.HasPeer(UserId));
        await PassAsync(TimeSpan.FromSeconds(22));
        Assert.False(Room.HasPeer(UserId));
    }

    [Fact]
    public async Task ClientBackBeforeTheServerNoticedTheLoss_KeepsItsPlace()
    {
        await JoinAsync(UserId, "old", Phone);

        Assert.Null((await ResumeAsync()).Error);
        Assert.False(await LoseAsync());

        Assert.True(Room.HasPeer(UserId));
        Assert.False(Room.IsHeld(UserId));
    }

    [Fact]
    public async Task OtherDeviceEpochOrUser_MayNotTakeThePlace()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();

        Assert.Equal(ErrorCode.Conflict, (await ResumeAsync(device: Desktop)).Error);
        Assert.Equal(ErrorCode.Conflict, (await ResumeAsync(epoch: Guid.NewGuid().ToString("N"))).Error);
        Assert.Equal(ErrorCode.Conflict, (await ResumeAsync(epoch: "")).Error);
        Assert.Equal(ErrorCode.Conflict, (await ResumeAsync(userId: OtherId)).Error);
        Assert.True(Room.IsHeld(UserId));
    }

    [Fact]
    public async Task ClientThatCannotReturn_LeavesAtOnce()
    {
        await JoinAsync(UserId, "old", Phone, isResumable: false);

        Assert.False(await LoseAsync());

        Assert.False(Room.HasPeer(UserId));
    }

    [Fact]
    public async Task PeerStillConnecting_LeavesAtOnce()
    {
        Connect("old", Phone);
        await _manager.JoinPeerAsync(RoomId, UserId, Epoch, "old", new PeerJoinOptions(IsResumable: true));

        Assert.False(await LoseAsync());

        Assert.False(Room.HasPeer(UserId));
    }

    [Fact]
    public async Task JoinFromAnotherDevice_TakesThePlace_AndTheOldOneCannotReturn()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();

        await JoinAsync(UserId, "desktop", Desktop);

        Assert.Equal(ErrorCode.Conflict, (await ResumeAsync()).Error);
        await PassAsync(KeepFor + TimeSpan.FromSeconds(2));
        Assert.True(Room.IsPeerOf(UserId, "desktop"));
        Assert.True(Room.HasPeer(UserId));
        Assert.Empty(_events.Of<HybridSessionPeerReplacedEvent>());
    }

    [Fact]
    public async Task LostSfu_LeavesNothingToReturnTo()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();
        await _gateway.RaiseConnectionLost();

        Assert.Equal(ErrorCode.Conflict, (await ResumeAsync()).Error);
    }

    [Fact]
    public async Task ReleasedPlace_IsGoneAtOnce_AndLivePeersStay()
    {
        await JoinAsync(OtherId, "other", Phone);
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();

        await _manager.ReleaseHeldPeersAsync(held => held.DeviceId == Phone && held.Address == "192.0.2.1");

        Assert.False(Room.HasPeer(UserId));
        Assert.True(Room.HasPeer(OtherId));
    }

    [Fact]
    public async Task ConnectionGoneAgainDuringTheReturn_LeavesNoPeerBehind()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();
        Connect("new", Phone);

        Assert.Null(await _manager.ResumePeerAsync(RoomId, UserId, Epoch, "new",
            _ => _connections.ClientConnections.TryRemove("new", out var _)));

        Assert.False(Room.HasPeer(UserId));
    }

    [Fact]
    public async Task HeldPeer_IsNotMoved()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();

        Assert.Equal(ErrorCode.Conflict, await _manager.MovePeerAsync(OtherId, RoomId, UserId, HallId));

        Assert.True(Room.IsHeld(UserId));
    }

    [Fact]
    public async Task Handler_AnswersBeforeLaterChanges_OrWithTheError()
    {
        await JoinAsync(UserId, "old", Phone);
        await LoseAsync();
        await PassAsync(TimeSpan.FromSeconds(3));
        var answeredFirst = false;
        _events.BeforePublish = _ =>
        {
            answeredFirst = _sent.Any(sent => sent.Message is HybridSessionResumeResponse);
            return Task.CompletedTask;
        };
        var handler = new HybridSessionResumeHandler(_manager, _sender.Object);
        Connect("new", Phone);

        var request = new HybridSessionResumeRequest(RoomId) { ClientEpoch = Epoch, SenderId = UserId };
        await handler.HandleMessage(request, "new");
        await handler.HandleMessage(request with { SenderId = OtherId }, "new");

        Assert.True(answeredFirst);
        Assert.Equal(2, _sent.Count);
        Assert.All(_sent, sent => Assert.Equal("new", sent.ConnectionId));
        Assert.Contains(UserId, Assert.IsType<HybridSessionResumeResponse>(_sent[0].Message).Peers.Keys);
        Assert.Equal(ErrorCode.Conflict, Assert.IsType<ErrorResponse>(_sent[1].Message).Code);
    }

    [Fact]
    public async Task Leave_FromANewConnection_EndsAHeldPlaceOnly()
    {
        await JoinAsync(UserId, "old", Phone);
        var handler = new LeaveSessionHandler(_manager, _sender.Object);
        var request = new LeaveSessionRequest(RoomId) { SenderId = UserId };

        await handler.HandleMessage(request, "new");
        Assert.True(Room.HasPeer(UserId));

        await LoseAsync();
        await handler.HandleMessage(request, "new");
        Assert.False(Room.HasPeer(UserId));
    }
}
