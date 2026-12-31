using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Handlers.Hybrid;
using Server.Application.Coordinator.Handlers.Users;
using Server.Application.Coordinator.Messaging;
using Server.Application.Coordinator.Roles;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Application.Coordinator.Sessions.Hybrid;
using Server.Application.Coordinator.Sessions.Hybrid.Peers;
using Server.Application.Coordinator.Users;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Models;
using Shared.Models.Notifications.CoordinatorInfo;
using Shared.Models.Requests.Coordinator;
using Shared.Models.Requests.SessionActions.HybridSession;
using Shared.Models.Responses;
using Shared.Models.Responses.Coordinator;
using Shared.Validation;

namespace Server.Application.Tests.Coordinator;

public class UserRelationsTests
{
    private const string CoordinatorId = "coordinator";
    private const int Alice = 1;
    private const int Bob = 2;

    private readonly Mock<IUserRelationRepository> _repository = new();
    private readonly Mock<IUserManager> _users = new();
    private readonly Mock<IMessageSender> _sender = new();
    private readonly Mock<IHybridSessionManager> _calls = new();
    private readonly List<UserRelation> _stored = [];
    private readonly UserRelations _relations;

    public UserRelationsTests()
    {
        _repository.Setup(r => r.GetByCoordinatorIdAsync(CoordinatorId)).ReturnsAsync(_stored);
        _users.Setup(u => u.GetUserAsync(It.IsInRange(1, 5000, Moq.Range.Inclusive))).ReturnsAsync((int id) => User(id));
        _users.Setup(u => u.GetAllUsersAsync()).ReturnsAsync(
            new Dictionary<int, UserModel> { [Alice] = User(Alice), [Bob] = User(Bob) });
        _relations = new UserRelations(NullLogger.Instance, _repository.Object, _users.Object, CoordinatorId);
    }

    private static UserModel User(int id) =>
        new(id, CoordinatorId, $"user{id}", UserState.Normal, UserStatus.Online, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    [Fact]
    public async Task ABlockedContact_IsAContactAgainOnceUnblocked()
    {
        await _relations.SetContactAsync(Alice, Bob, true);
        await _relations.SetBlockedAsync(Alice, Bob, true);
        Assert.True(_relations.IsBlocked(Alice, Bob));
        Assert.False(_relations.IsBlocked(Bob, Alice));
        Assert.True(_relations.IsBlockedBetween(Bob, Alice));

        var (error, relation) = await _relations.SetBlockedAsync(Alice, Bob, false);
        Assert.Null(error);
        Assert.Equal(new UserRelation(Alice, Bob, true, false), relation);

        await _relations.SetContactAsync(Alice, Bob, false);
        Assert.Empty(_relations.Of(Alice));
        _repository.Verify(r => r.SaveAsync(new UserRelation(Alice, Bob, false, false)), Times.Once);
    }

    [Fact]
    public async Task WhatIsSetAlready_IsNotSavedAgain()
    {
        await _relations.SetBlockedAsync(Alice, Bob, true);
        Assert.Null((await _relations.SetBlockedAsync(Alice, Bob, true)).Error);
        _repository.Verify(r => r.SaveAsync(It.IsAny<UserRelation>()), Times.Once);
    }

    [Fact]
    public async Task OneselfAndUnknownUsers_AreRefused()
    {
        Assert.Equal(ErrorCode.CannotTargetSelf, (await _relations.SetBlockedAsync(Alice, Alice, true)).Error);
        Assert.Equal(ErrorCode.UserNotFound, (await _relations.SetContactAsync(Alice, 9999, true)).Error);
    }

    [Fact]
    public async Task AFailedSave_ChangesNothing()
    {
        _repository.Setup(r => r.SaveAsync(It.IsAny<UserRelation>())).ThrowsAsync(new IOException("Save failed"));
        Assert.Equal(ErrorCode.Internal, (await _relations.SetBlockedAsync(Alice, Bob, true)).Error);
        Assert.False(_relations.IsBlocked(Alice, Bob));
    }

    [Fact]
    public async Task PastTheLimit_OnlyKnownUsersCanBeChanged()
    {
        _stored.AddRange(Enumerable.Range(2, Limits.UserRelationsMaxCount).Select(id => new UserRelation(Alice, id, true, false)));
        await _relations.LoadAsync();
        Assert.Equal(ErrorCode.TooManyUserRelations, (await _relations.SetBlockedAsync(Alice, 4000, true)).Error);
        Assert.Null((await _relations.SetBlockedAsync(Alice, Bob, true)).Error);
    }

    [Fact]
    public async Task ADeletedUser_IsForgottenOnBothSides()
    {
        _stored.AddRange([new(Alice, Bob, true, false), new(Bob, Alice, false, true)]);
        await _relations.LoadAsync();
        _users.Raise(u => u.UserDeleted += null, Bob);
        Assert.Empty(_relations.Of(Alice));
        Assert.False(_relations.IsBlocked(Bob, Alice));
    }

    private SetBlockedHandler BlockHandler()
    {
        var chats = new Mock<IChatSessionManager>();
        chats.Setup(c => c.GetAllSessions()).Returns([]);
        var states = new Mock<IChatReadStateRepository>();
        states.Setup(r => r.GetPositionsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<int, int>());
        var reads = new ChatReadService(NullLogger.Instance, states.Object, _sender.Object, chats.Object,
            Mock.Of<IChatReadAudience>(), _relations);
        return new SetBlockedHandler(_relations, _users.Object, reads, _calls.Object, _sender.Object);
    }

    [Fact]
    public async Task Block_TellsOnlyTheDevicesOfTheSender_AndEndsTheirDirectCall()
    {
        await BlockHandler().HandleMessage(new CoordinatorSetBlockedRequest(Bob, true) { SenderId = Alice }, "phone");

        _sender.Verify(s => s.SendMessageById("phone",
            It.Is<CoordinatorUserRelationResponse>(r => r.Relation.IsBlocked && r.Relation.User.Id == Bob)), Times.Once);
        _sender.Verify(s => s.SendMessageByUserId(Alice,
            It.Is<CoordinatorUserRelationChangedNotification>(n => n.Relation.IsBlocked)), Times.Once);
        _sender.Verify(s => s.SendMessageByUserId(Bob, It.IsAny<BaseMessage>()), Times.Never);
        _sender.Verify(s => s.BroadcastMessage(It.IsAny<BaseMessage>()), Times.Never);
        _calls.Verify(c => c.EndDirectCallAsync(Alice, Bob), Times.Once);
    }

    [Fact]
    public async Task Unblock_AndARefusedBlock_EndNoCall()
    {
        await _relations.SetBlockedAsync(Alice, Bob, true);
        await BlockHandler().HandleMessage(new CoordinatorSetBlockedRequest(Bob, false) { SenderId = Alice }, "phone");
        await BlockHandler().HandleMessage(new CoordinatorSetBlockedRequest(Alice, true) { SenderId = Alice }, "phone");
        _calls.Verify(c => c.EndDirectCallAsync(It.IsAny<int>(), It.IsAny<int>()), Times.Never);
        _sender.Verify(s => s.SendMessageById("phone",
            It.Is<ErrorResponse>(r => r.Code == ErrorCode.CannotTargetSelf)), Times.Once);
    }

    [Fact]
    public async Task TheList_HasTheUsersWithBothFlags()
    {
        await _relations.SetContactAsync(Alice, Bob, true);
        await new UserRelationsHandler(_relations, _users.Object, _sender.Object)
            .HandleMessage(new CoordinatorUserRelationsRequest { SenderId = Alice }, "phone");
        _sender.Verify(s => s.SendMessageById("phone", It.Is<CoordinatorUserRelationsResponse>(r =>
            r.Relations.Count == 1 && r.Relations[0].User.Id == Bob && r.Relations[0].IsContact
            && !r.Relations[0].IsBlocked)), Times.Once);
    }

    [Fact]
    public async Task APoke_OfWhoBlockedTheSender_IsRefused()
    {
        await _relations.SetBlockedAsync(Bob, Alice, true);
        var peers = new Mock<IHybridSessionPeerManager>();
        var session = new Mock<IHybridSession>();
        session.Setup(s => s.PeerManager).Returns(peers.Object);
        session.Setup(s => s.Model).Returns(Core.Models.HybridSession.HybridSessionModel.Create(CoordinatorId, "Voice", 10,
            Shared.Enums.WebRTC.WebRTCEngine.Mediasoup));
        var found = session.Object;
        _calls.Setup(c => c.TryGetSession(7, out found)).Returns(true);
        var handler = new HybridSessionPokeHandler(_calls.Object, _sender.Object, _relations);

        await handler.HandleMessage(new HybridSessionPokeRequest(7, Bob) { SenderId = Alice }, "phone");
        peers.Verify(p => p.PokeAsync(Alice, Bob, It.IsAny<string?>()), Times.Never);
        _sender.Verify(s => s.SendMessageById("phone",
            It.Is<ErrorResponse>(r => r.Code == ErrorCode.InsufficientPermissions)), Times.Once);

        await handler.HandleMessage(new HybridSessionPokeRequest(7, Alice) { SenderId = Bob }, "phone");
        peers.Verify(p => p.PokeAsync(Bob, Alice, It.IsAny<string?>()), Times.Once);
    }

    [Fact]
    public void FrozenUsersKeepTheirRelations_AndBotsHaveNone()
    {
        BaseMessage[] requests =
        [
            new CoordinatorUserRelationsRequest(), new CoordinatorSetContactRequest(Bob, true),
            new CoordinatorSetBlockedRequest(Bob, true)
        ];
        Assert.All(requests, request =>
        {
            Assert.Equal(RequestPolicy.Open, RequestPolicies.Of(request));
            Assert.True(RequestPolicies.IsAllowedWhenFrozen(request));
            Assert.True(RequestPolicies.IsRefusedForBots(request));
        });
    }
}
