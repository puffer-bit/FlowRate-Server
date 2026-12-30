using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Abstractions.Gateway;
using Server.Application.Coordinator;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Heartbeat;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Sessions;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Server.Application.Coordinator.Users;
using Server.Core.Models.Coordinator;
using Server.Core.Models.User;

namespace Server.Application.Tests.Coordinator;

/// <summary>Only a connection the network ended keeps the place of its user in voice.</summary>
public class LostConnectionTests
{
    private const int UserId = 1;

    private readonly Mock<ISessionManager> _sessions = new();
    private readonly Mock<IHybridSessionManager> _voice = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly Mock<IConnectionManager> _connections = new();
    private readonly Mock<IHeartbeatManager> _heartbeats = new();
    private readonly Mock<IClientConnection> _connection = new();
    private readonly UserModel _user = UserModel.Create("coordinator", "alice", "192.0.2.1", DateTimeOffset.UtcNow);
    // Subscribes to the events above
    private readonly CoordinatorInstance _coordinator;

    public LostConnectionTests()
    {
        _user.Id = UserId;
        _connection.Setup(c => c.ConnectionId).Returns("connection");
        _connection.Setup(c => c.UserId).Returns(UserId);
        _connection.Setup(c => c.IpEndpoint).Returns("192.0.2.1");
        _connection.Setup(c => c.LastHeartbeat).Returns(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var connection = _connection.Object;
        _connections.Setup(c => c.TryGetConnectionById("connection", out connection)).Returns(true);
        // Removing closes the connection, as the real one does: whether it was lost has to be asked before
        _connections.Setup(c => c.TryRemoveConnectionById("connection", out connection)).Returns(true).Callback(() =>
        {
            _connection.Setup(c => c.IsClosed).Returns(true);
            _connection.Setup(c => c.IsLost).Returns(false);
        });
        _users.Setup(u => u.GetUserAsync(UserId)).ReturnsAsync(_user);
        _voice.Setup(v => v.HoldConnectionAsync(UserId, "connection", "192.0.2.1", It.IsAny<TimeSpan>()))
            .ReturnsAsync(true);

        var model = CoordinatorInstanceModel.Create("coordinator", "127.0.0.1", 5000, DateTimeOffset.UtcNow);
        _coordinator = new CoordinatorInstance(new CoordinatorInstanceContext(model, "1.0"), NullLogger.Instance,
            _sessions.Object, _voice.Object, _users.Object, Mock.Of<IMessageSender>(), Mock.Of<IMessageRouter>(),
            Mock.Of<IGatewayService>(), _connections.Object, _heartbeats.Object);
    }

    private void Close() => _connections.Raise(c => c.ConnectionClosed += null, "connection");
    private void TimeOut() => _heartbeats.Raise(h => h.TimeoutOccured += null, "connection");

    private void AssertKept(Times times) => _voice.Verify(
        v => v.HoldConnectionAsync(UserId, "connection", "192.0.2.1", It.IsAny<TimeSpan>()), times);

    private void AssertRemoved(Times times) =>
        _sessions.Verify(s => s.RemoveConnectionFromAllSessionsAsync(UserId, "connection"), times);

    [Fact]
    public void Lost_KeepsThePlace()
    {
        _connection.Setup(c => c.IsLost).Returns(true);

        Close();

        AssertKept(Times.Once());
        AssertRemoved(Times.Never());
        _users.Verify(u => u.KeepOnlinePlace(UserId, It.IsAny<TimeSpan>()));
        _voice.Verify(v => v.ReleaseHeldPeersAsync(It.IsAny<Func<HeldPeer, bool>>()), Times.Never);
    }

    [Fact]
    public void ClosedOnPurpose_LeavesAtOnce()
    {
        Close();

        AssertKept(Times.Never());
        AssertRemoved(Times.Once());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Silent_KeepsThePlace_UnlessTheServerClosedIt(bool isClosed)
    {
        _connection.Setup(c => c.IsClosed).Returns(isClosed);

        TimeOut();

        AssertKept(isClosed ? Times.Never() : Times.Once());
        AssertRemoved(isClosed ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(15, 45)]
    [InlineData(40, 20)]
    [InlineData(300, 20)]
    public void ThePlaceIsKept_FromTheLastSignOfTheClient(int silentFor, int expected)
    {
        _connection.Setup(c => c.LastHeartbeat)
            .Returns(DateTimeOffset.UtcNow.AddSeconds(-silentFor).ToUnixTimeMilliseconds());

        TimeOut();

        _voice.Verify(v => v.HoldConnectionAsync(UserId, "connection", "192.0.2.1",
            It.Is<TimeSpan>(keepFor => Math.Abs(keepFor.TotalSeconds - expected) < 2)), Times.Once);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void PlaceOfAnApplicationThatWasStartedAnew_IsGivenUp(bool isSameDevice, bool isStartedAnew, bool isGivenUp)
    {
        var device = Guid.NewGuid();
        _connection.Setup(c => c.IsLost).Returns(true);
        _connection.Setup(c => c.UserSessionId).Returns(device);
        _connections.Setup(c => c.GetUserConnections(UserId)).Returns([Mock.Of<IClientConnection>(c =>
            c.ConnectionId == "new" && c.UserSessionId == (isSameDevice ? device : Guid.NewGuid())
            && c.IsStartedAnew == isStartedAnew)]);

        Close();

        _voice.Verify(v => v.ReleaseHeldPeersAsync(It.IsAny<Func<HeldPeer, bool>>()),
            isGivenUp ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData("banned")]
    [InlineData("frozen")]
    [InlineData("deleted")]
    public void WhoMayNotReturnAnyMore_LosesThePlaceJustKept(string why)
    {
        if (why == "banned") _user.Ban();
        else if (why == "frozen") _user.Suspend(null);
        else _users.Setup(u => u.GetUserAsync(UserId)).ReturnsAsync((UserModel?)null);
        _connection.Setup(c => c.IsLost).Returns(true);

        Close();

        _voice.Verify(v => v.ReleaseHeldPeersAsync(It.Is<Func<HeldPeer, bool>>(matches =>
            matches(new HeldPeer(UserId, null, null)) && !matches(new HeldPeer(2, null, null)))), Times.Once);
        _users.Verify(u => u.KeepOnlinePlace(It.IsAny<int>(), It.IsAny<TimeSpan>()), Times.Never);
    }

    [Fact]
    public void DeletedUser_IsTakenOutOfVoice()
    {
        _users.Raise(u => u.UserDeleted += null, UserId);

        _sessions.Verify(s => s.RemoveUserFromAllSessionsAsync(UserId), Times.Once);
        Assert.NotNull(_coordinator);
    }
}
