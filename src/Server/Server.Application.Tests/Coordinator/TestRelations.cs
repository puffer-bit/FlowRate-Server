using Server.Application.Coordinator.Users;
using Server.Core.Models.User;
using Shared.Enums;

namespace Server.Application.Tests.Coordinator;

/// <summary>Relations of users in memory only; the tests say who blocked whom.</summary>
internal sealed class TestRelations : IUserRelations
{
    private readonly Dictionary<(int Owner, int Target), UserRelation> _relations = new();

    /// <summary>Nobody keeps anything about anyone.</summary>
    public static TestRelations None => new();

    public void Block(int ownerUserId, int targetUserId) =>
        _relations[(ownerUserId, targetUserId)] = new UserRelation(ownerUserId, targetUserId, false, true);

    public Task LoadAsync() => Task.CompletedTask;

    public IReadOnlyList<UserRelation> Of(int ownerUserId) =>
        _relations.Values.Where(relation => relation.OwnerUserId == ownerUserId).ToList();

    public bool IsBlocked(int ownerUserId, int targetUserId) =>
        _relations.TryGetValue((ownerUserId, targetUserId), out var relation) && relation.IsBlocked;

    public Task<(ErrorCode? Error, UserRelation? Relation)> SetContactAsync(int ownerUserId, int targetUserId,
        bool isContact) => throw new NotSupportedException();

    public Task<(ErrorCode? Error, UserRelation? Relation)> SetBlockedAsync(int ownerUserId, int targetUserId,
        bool isBlocked) => throw new NotSupportedException();
}
