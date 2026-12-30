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
using Server.Core.Models.TextChat;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.DataTransferObjects;
using Shared.Models.DataTransferObjects.ChatSession.Messages;
using Shared.Models.Notifications.SessionInfo;
using Shared.Models.Requests.SessionActions.ChatSession;
using Shared.Models.Requests.SessionActions.Generic;

namespace Server.Application.Tests.Coordinator;

/// <summary>A member of a chat call loses the connection to the server while the media goes on.</summary>
public sealed class ChatCallResumeTests : IDisposable
{
    private const int ChatId = 7;
    private static readonly TimeSpan KeepFor = TimeSpan.FromSeconds(60);
    private static readonly Guid CallId = Guid.NewGuid();
    private static readonly Dictionary<int, Guid> DeviceOf = new() { [1] = Guid.NewGuid(), [2] = Guid.NewGuid() };

    private readonly FakeSfuGateway _gateway = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly ConnectionsContext _connections = new();
    private readonly Mock<IMessageSender> _sender = new();
    private readonly List<(string Device, BaseMessage Message)> _sent = [];
    private readonly HybridSessionManager _manager;
    private HybridSessionPeerManager _peers = null!;

    public ChatCallResumeTests()
    {
        var chat = ChatSessionModel.Create("server", "Direct", 1);
        chat.Id = ChatId;
        chat.SetAudience(ChatKind.Direct, new[] { 1, 2 });
        var chats = new Mock<IChatSessionManager>();
        chats.Setup(c => c.TryGetSession(ChatId, out chat)).Returns(true);
        chats.Setup(c => c.AddCallSystemMessageAsync(It.IsAny<int>(), It.IsAny<ChatSystemContent>()))
            .ReturnsAsync((ErrorCode?)null);
        var users = new Mock<IUserManager>();
        users.Setup(u => u.GetUserAsync(It.IsAny<int>())).ReturnsAsync((int id) => new UserModel(id, "c", $"user{id}",
            UserState.Normal, UserStatus.Online, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

        var events = new RecordingEventBus();
        var factory = new Mock<IVideoSessionFactory>();
        factory.Setup(f => f.CreateHybridSession(It.IsAny<HybridSessionModel>(), It.IsAny<ICoordinatorEventBus>(),
                It.IsAny<ISFUNodeSelector>()))
            .Returns((HybridSessionModel model, ICoordinatorEventBus _, ISFUNodeSelector _) =>
            {
                _peers = new HybridSessionPeerManager(NullLogger.Instance, events, model, _time);
                _peers.ChangeGatewayAsync(_gateway).GetAwaiter().GetResult();
                return Mock.Of<IHybridSession>(s => s.Model == model && s.PeerManager == _peers);
            });
        _sender.Setup(s => s.SendMessageById(It.IsAny<string>(), It.IsAny<BaseMessage>()))
            .Callback((string device, BaseMessage message) =>
            {
                lock (_sent) _sent.Add((device, message));
            });
        _manager = new HybridSessionManager(NullLogger.Instance, events, factory.Object, Mock.Of<ISFUNodeSelector>(),
            Mock.Of<IVideoSessionRepository>(), chats.Object, users.Object, _sender.Object, _connections, _time,
            _ => Task.CompletedTask, "server");
    }

    public void Dispose() => _manager.Dispose();

    private void Connect(int userId, string connectionId, Guid? device = null)
    {
        var deviceId = device ?? DeviceOf[userId];
        _connections.ClientConnections[connectionId] = Mock.Of<IClientConnection>(c =>
            c.ConnectionId == connectionId && c.UserSessionId == deviceId);
        _connections.UserConnections[userId] = [connectionId];
    }

    private Task<bool> LoseAsync(int userId, string connectionId)
    {
        _connections.ClientConnections.TryRemove(connectionId, out _);
        _connections.UserConnections.TryRemove(userId, out _);
        return _manager.HoldConnectionAsync(userId, connectionId, "192.0.2.1", KeepFor);
    }

    private async Task EnterAsync(int userId, string connectionId, ChatCallAction action)
    {
        Connect(userId, connectionId);
        Assert.Null((await _manager.ChangeCallAsync(
            new ChatCallRequest(ChatId, CallId, action, null) { SenderId = userId }, connectionId)).Error);
        Assert.Null((await _manager.JoinPeerAsync(ChatId, userId, $"epoch{userId}", connectionId,
            new PeerJoinOptions(IsResumable: true))).result);
        Assert.Null(await _peers.ConnectPeerAsync(userId, FakeSfuGateway.Dtls()));
    }

    private async Task TalkAsync()
    {
        await EnterAsync(1, "one", ChatCallAction.Start);
        await EnterAsync(2, "two", ChatCallAction.Join);
    }

    private Task<ErrorCode?> ResumeAsync(int userId, string connectionId, Action<ResumedPeer>? answer = null) =>
        _manager.ResumePeerAsync(ChatId, userId, $"epoch{userId}", connectionId, answer ?? (_ => { }));

    private async Task PassAsync(TimeSpan time)
    {
        for (var passed = TimeSpan.Zero; passed < time; passed += TimeSpan.FromSeconds(1))
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5);
        }
    }

    private ChatCallDTO LastCall(string device)
    {
        lock (_sent)
            return _sent.Where(sent => sent.Device == device).Select(sent => sent.Message)
                .OfType<ChatCallChangedNotification>().Last().Call;
    }

    private static ChatCallParticipantState StateOf(ChatCallDTO call, int userId) =>
        call.Participants.Single(p => p.UserId == userId).State;

    [Fact]
    public async Task Return_PutsTheNewConnectionIntoTheCall_BeforeTheAnswer()
    {
        await TalkAsync();
        Assert.True(await LoseAsync(1, "one"));
        Assert.Equal(ChatCallParticipantState.Joined, StateOf(LastCall("two"), 1));

        Connect(1, "back");
        var wasSelected = false;
        Assert.Null(await ResumeAsync(1, "back", _ => wasSelected = LastCall("back").IsSelectedDevice));
        Assert.True(wasSelected);

        // The time of the loss passes without a trace
        await PassAsync(KeepFor + TimeSpan.FromSeconds(5));
        Assert.True(_manager.IsInCall(1));
        Assert.True(_peers.HasPeer(1));
        Assert.Equal(ChatCallState.Active, LastCall("two").State);
    }

    [Fact]
    public async Task NoReturnInTime_LeavesTheCall_WhichGoesOnForTheOther()
    {
        await TalkAsync();
        await LoseAsync(1, "one");

        await PassAsync(KeepFor + TimeSpan.FromSeconds(5));

        Assert.False(_manager.IsInCall(1));
        Assert.True(_manager.IsInCall(2));
        Assert.Equal(ChatCallParticipantState.Left, StateOf(LastCall("two"), 1));
        Connect(1, "back");
        Assert.Equal(ErrorCode.NotMember, await ResumeAsync(1, "back"));
    }

    [Fact]
    public async Task BothLost_TheCallEndsWithTheLastPlace()
    {
        await TalkAsync();
        await LoseAsync(1, "one");
        await PassAsync(TimeSpan.FromSeconds(20));
        await LoseAsync(2, "two");

        await PassAsync(TimeSpan.FromSeconds(45));
        Assert.True(_manager.IsInCall(2));
        await PassAsync(TimeSpan.FromSeconds(20));

        Assert.False(_manager.IsInCall(2));
        Assert.False(_manager.TryGetSession(ChatId, out _));
    }

    [Fact]
    public async Task ClientBackBeforeTheServerNoticedTheLoss_StaysInTheCall()
    {
        await TalkAsync();
        Connect(1, "back");
        Assert.Null(await ResumeAsync(1, "back"));

        _connections.ClientConnections.TryRemove("one", out _);
        Assert.False(await _manager.HoldConnectionAsync(1, "one", "192.0.2.1", KeepFor));

        Assert.True(_manager.IsInCall(1));
        Assert.True(_peers.HasPeer(1));
    }

    [Fact]
    public async Task AnotherDevice_TakesTheHeldPlace_AndTheOldOneCannotReturn()
    {
        await TalkAsync();
        await LoseAsync(1, "one");
        Connect(1, "phone", Guid.NewGuid());
        Assert.Null((await _manager.ChangeCallAsync(
            new ChatCallRequest(ChatId, CallId, ChatCallAction.Join, null) { SenderId = 1 }, "phone")).Error);

        _connections.ClientConnections["back"] = Mock.Of<IClientConnection>(c =>
            c.ConnectionId == "back" && c.UserSessionId == DeviceOf[1]);
        Assert.Equal(ErrorCode.CallAnsweredElsewhere, await ResumeAsync(1, "back"));
        await PassAsync(KeepFor + TimeSpan.FromSeconds(5));

        Assert.True(_manager.IsInCall(1));
        Assert.True(LastCall("phone").IsSelectedDevice);
    }

    [Fact]
    public async Task Leave_FromANewConnection_LeavesTheCallOnlyWhileTheOldOneIsLost()
    {
        await TalkAsync();
        var handler = new LeaveSessionHandler(_manager, _sender.Object);
        var request = new LeaveSessionRequest(ChatId) { SenderId = 1 };

        await handler.HandleMessage(request, "back");
        Assert.True(_manager.IsInCall(1));

        await LoseAsync(1, "one");
        await handler.HandleMessage(request, "back");
        Assert.False(_manager.IsInCall(1));
        Assert.Equal(ChatCallParticipantState.Left, StateOf(LastCall("two"), 1));
    }

    [Fact]
    public async Task PlaceGivenUp_LeavesTheCallAtOnce()
    {
        await TalkAsync();
        await LoseAsync(1, "one");

        await _manager.ReleaseHeldPeersAsync(held => held.UserId == 1);

        Assert.False(_manager.IsInCall(1));
        Assert.True(_manager.IsInCall(2));
    }

    [Fact]
    public async Task LostBeforeTheMediaWasConnected_LeavesTheCallAtOnce()
    {
        await EnterAsync(1, "one", ChatCallAction.Start);
        Connect(2, "two");
        await _manager.ChangeCallAsync(new ChatCallRequest(ChatId, CallId, ChatCallAction.Join, null) { SenderId = 2 },
            "two");

        Assert.False(await LoseAsync(2, "two"));
        Assert.False(_manager.IsInCall(2));
        Assert.True(_manager.IsInCall(1));
    }
}
