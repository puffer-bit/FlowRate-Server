using Moq;
using Server.Application.Coordinator.Handlers.Chat;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Core.Models;
using Server.Core.Models.TextChat;
using Shared.Enums;
using Shared.Models.Requests.SessionActions.ChatSession;

namespace Server.Application.Tests.Coordinator;

/// <summary>Who may delete a message of someone else: ManageMessages, and in a server channel a higher role.</summary>
public sealed class DeleteMessageHandlerTests
{
    private const int ChannelId = 7;
    private const int GroupId = 8;
    private const int ModeratorId = 2;
    private const int PlainId = 3;
    private const int AdminId = 4;
    private const int PeerModeratorId = 5;

    private readonly Mock<IChatSessionManager> _chats = new();
    private readonly Mock<ICoordinatorPermissions> _permissions = new();
    private readonly DeleteTextMessageHandler _handler;
    private Func<int, Task<bool>>? _mayDeleteOthersOf;

    public DeleteMessageHandlerTests()
    {
        var channel = ChatSessionModel.Create("coordinator", "general", AdminId);
        channel.Id = ChannelId;
        var group = ChatSessionModel.Create("coordinator", "friends", AdminId);
        group.Id = GroupId;
        group.SetAudience(ChatKind.Group, [AdminId, ModeratorId, PlainId]);
        _chats.Setup(c => c.TryGetSession(ChannelId, out channel)).Returns(true);
        _chats.Setup(c => c.TryGetSession(GroupId, out group)).Returns(true);
        _chats.Setup(c => c.DeleteMessageAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<Func<int, Task<bool>>?>()))
            .Callback((int _, int _, int _, Func<int, Task<bool>>? mayDeleteOthersOf) =>
                _mayDeleteOthersOf = mayDeleteOthersOf)
            .ReturnsAsync((Shared.Enums.ErrorCode?)null);

        var moderators = new HashSet<int> { ModeratorId, AdminId, PeerModeratorId };
        _permissions.Setup(p => p.HasIn(It.IsAny<int>(), It.IsAny<SessionModel>(), Permission.ManageMessages))
            .Returns((int userId, SessionModel _, Permission _) => moderators.Contains(userId));
        var positions = new Dictionary<int, int>
            { [ModeratorId] = 1, [PeerModeratorId] = 1, [PlainId] = 0, [AdminId] = 2 };
        _permissions.Setup(p => p.HighestPositionOfAsync(It.IsAny<int>()))
            .ReturnsAsync((int userId) => positions[userId]);

        _handler = new DeleteTextMessageHandler(_chats.Object, Mock.Of<IMessageSender>(), _permissions.Object);
    }

    private async Task<Func<int, Task<bool>>?> RuleFor(int senderId, int chatId)
    {
        var request = new DeleteMessageRequest(chatId, 1) { SenderId = senderId };
        await _handler.HandleMessage(request, "connection");
        return _mayDeleteOthersOf;
    }

    [Fact]
    public async Task InAServerChannel_AModeratorDeletesMessagesOfLowerUsersOnly()
    {
        var rule = await RuleFor(ModeratorId, ChannelId);

        Assert.NotNull(rule);
        Assert.True(await rule(PlainId));
        Assert.False(await rule(AdminId));
        Assert.False(await rule(PeerModeratorId));
    }

    [Fact]
    public async Task WithoutManageMessages_NoMessageOfOthersIsDeleted()
    {
        Assert.Null(await RuleFor(PlainId, ChannelId));
    }

    [Fact]
    public async Task InAGroup_RanksDoNotCount()
    {
        var rule = await RuleFor(ModeratorId, GroupId);

        Assert.NotNull(rule);
        Assert.True(await rule(AdminId));
    }
}
