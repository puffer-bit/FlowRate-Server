using Server.Core.Models.Coordinator;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Sessions;
using Server.Application.Coordinator.Heartbeat;
using Server.Application.Coordinator;
using Server.Application.Abstractions.Gateway;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Authentication;
using Server.Application.Coordinator.Connections;
using Server.Application.Coordinator.Handlers.Users.Security;
using Server.Application.Coordinator.Media;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Users;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.DataTransferObjects;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Models.Requests.Coordinator.Security;
using Shared.Models.Responses;
using Shared.Models.Responses.Coordinator.Security;

namespace Server.Application.Tests.Coordinator;

public class UserDeleteAccountHandlerTests
{
    private const int UserId = 1;
    private const string Connection = "connection";
    private const string Coordinator = "coordinator";
    private static readonly string AvatarId = new('a', 32);

    private readonly Mock<IUserManager> _users = new();
    private readonly Mock<IUserSecurityService> _security = new();
    private readonly Mock<IMediaService> _media = new();
    private readonly Mock<IPushDeviceRepository> _pushDevices = new();
    private readonly Mock<IConnectionManager> _connections = new();
    private readonly Mock<IMessageSender> _sender = new();
    private readonly Mock<IClientConnection> _phone = new();
    private readonly Mock<IClientConnection> _desktop = new();
    private readonly List<BaseMessage> _sent = [];
    private readonly UserDeleteAccountHandler _handler;

    public UserDeleteAccountHandlerTests()
    {
        var user = new UserModel(UserId, Coordinator, "alice", UserState.Normal, UserStatus.Online, DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);
        user.SetAvatar(AvatarAddress.Of(AvatarId));
        _users.Setup(u => u.GetUserAsync(UserId)).ReturnsAsync(user);
        _users.Setup(u => u.DeleteUser(UserId)).ReturnsAsync((ErrorCode?)null);
        _security.Setup(s => s.CheckProofAsync(UserId, "secret", null)).ReturnsAsync(true);
        _connections.Setup(c => c.GetUserConnections(UserId)).Returns([_phone.Object, _desktop.Object]);
        _sender.Setup(s => s.SendMessageById(Connection, It.IsAny<BaseMessage>()))
            .Callback((string _, BaseMessage message) => _sent.Add(message));
        _handler = new UserDeleteAccountHandler(NullLogger.Instance, _sender.Object,
            new UserSecurityReplies(_security.Object),
            new UserRemoval(NullLogger.Instance, _users.Object, _media.Object, _pushDevices.Object, Coordinator),
            _connections.Object);
    }

    private Task Delete(string? password) => _handler.HandleMessage(
        new UserDeleteAccountRequest(new UserSecurityProofDTO(password, null)) { SenderId = UserId }, Connection);

    [Fact]
    public async Task Delete_RemovesTheUserWithTheAvatarAndThePushDevices()
    {
        await Delete("secret");

        Assert.IsType<UserDeleteAccountResponse>(Assert.Single(_sent));
        _users.Verify(u => u.DeleteUser(UserId), Times.Once);
        _media.Verify(m => m.RemoveAvatarAsync(AvatarId, It.IsAny<CancellationToken>()), Times.Once);
        _pushDevices.Verify(p => p.RemoveByUserAsync(Coordinator, UserId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Delete_TellsAndClosesEveryConnectionOfTheUser()
    {
        await Delete("secret");

        foreach (var connection in new[] { _phone, _desktop })
        {
            connection.Verify(c => c.Send(It.Is<CoordinatorUserDeletedNotification>(n => n.UserId == UserId)));
            connection.Verify(c => c.Close(It.IsAny<ConnectionCloseReason>()));
        }
    }

    [Fact]
    public async Task Delete_WithAWrongPassword_DeletesNothing()
    {
        await Delete("wrong");

        Assert.Equal(ErrorCode.ProofRequired, Assert.IsType<ErrorResponse>(Assert.Single(_sent)).Code);
        _users.Verify(u => u.DeleteUser(It.IsAny<int>()), Times.Never);
        _phone.Verify(c => c.Close(It.IsAny<ConnectionCloseReason>()), Times.Never);
    }

    [Fact]
    public async Task Delete_IsDone_WhenTheAvatarCannotBeRemoved()
    {
        _media.Setup(m => m.RemoveAvatarAsync(AvatarId, It.IsAny<CancellationToken>())).ThrowsAsync(new IOException());

        await Delete("secret");

        Assert.IsType<UserDeleteAccountResponse>(Assert.Single(_sent));
        _phone.Verify(c => c.Close(It.IsAny<ConnectionCloseReason>()));
    }

    [Fact]
    public void Delete_IsOpenToAFrozenUser_AndRefusedForBots()
    {
        var request = new UserDeleteAccountRequest(null);

        Assert.Equal(RequestPolicy.Open, RequestPolicies.Of(request));
        Assert.True(RequestPolicies.IsAllowedWhenFrozen(request));
        Assert.True(RequestPolicies.IsRefusedForBots(request));
    }

    /// <summary>The control panel deletes through the coordinator: nobody waits for an answer over a connection.</summary>
    [Fact]
    public async Task DeletedByThePanel_IsRemovedAndDisconnected()
    {
        var error = await CreateCoordinator().DeleteUserAsync(UserId);

        Assert.Null(error);
        _users.Verify(u => u.DeleteUser(UserId), Times.Once);
        _pushDevices.Verify(p => p.RemoveByUserAsync(Coordinator, UserId, It.IsAny<CancellationToken>()), Times.Once);
        foreach (var connection in new[] { _phone, _desktop })
        {
            connection.Verify(c => c.Send(It.Is<CoordinatorUserDeletedNotification>(n => n.UserId == UserId)), Times.Once);
            connection.Verify(c => c.Close(), Times.Once);
        }
    }

    [Fact]
    public async Task DeletedByThePanel_KeepsTheConnectionsWhenItFails()
    {
        _users.Setup(u => u.DeleteUser(UserId)).ReturnsAsync(ErrorCode.UserNotFound);

        Assert.Equal(ErrorCode.UserNotFound, await CreateCoordinator().DeleteUserAsync(UserId));

        _phone.Verify(c => c.Close(), Times.Never);
    }

    private CoordinatorInstance CreateCoordinator() => new(
        new CoordinatorInstanceContext(
            CoordinatorInstanceModel.Create(Coordinator, "127.0.0.1", 5000, DateTimeOffset.UtcNow), "1.0"),
        NullLogger.Instance, new Mock<ISessionManager>().Object, new Mock<IHybridSessionManager>().Object,
        _users.Object, _sender.Object, new Mock<IMessageRouter>().Object, new Mock<IGatewayService>().Object,
        _connections.Object, new Mock<IHeartbeatManager>().Object,
        userRemoval: new UserRemoval(NullLogger.Instance, _users.Object, _media.Object, _pushDevices.Object, Coordinator));
}
