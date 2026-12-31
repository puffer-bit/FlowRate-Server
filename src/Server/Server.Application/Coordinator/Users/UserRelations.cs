using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Sessions.Chat;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Validation;

namespace Server.Application.Coordinator.Users;

public sealed class UserRelations : IUserRelations
{
    private readonly ILogger _logger;
    private readonly IUserRelationRepository _repository;
    private readonly IUserManager _users;
    private readonly string _coordinatorInstanceId;

    // By the owner, then by the user it is about
    private readonly Dictionary<int, Dictionary<int, UserRelation>> _relations = new();
    private readonly Lock _lock = new();
    // One change at a time, so that two of one user do not both start from the same relation
    private readonly AsyncLock _changes = new();

    public UserRelations(ILogger logger, IUserRelationRepository repository, IUserManager users,
        string coordinatorInstanceId)
    {
        _logger = logger;
        _repository = repository;
        _users = users;
        _coordinatorInstanceId = coordinatorInstanceId;
        users.UserDeleted += Forget;
    }

    public async Task LoadAsync()
    {
        var relations = await _repository.GetByCoordinatorIdAsync(_coordinatorInstanceId);
        lock (_lock)
        {
            _relations.Clear();
            foreach (var relation in relations)
                Keep(relation);
        }
    }

    public IReadOnlyList<UserRelation> Of(int ownerUserId)
    {
        lock (_lock)
            return _relations.TryGetValue(ownerUserId, out var relations) ? relations.Values.ToList() : [];
    }

    public bool IsBlocked(int ownerUserId, int targetUserId)
    {
        lock (_lock)
            return Find(ownerUserId, targetUserId) is { IsBlocked: true };
    }

    public Task<(ErrorCode? Error, UserRelation? Relation)> SetContactAsync(int ownerUserId, int targetUserId,
        bool isContact) =>
        ChangeAsync(ownerUserId, targetUserId, relation => relation with { IsContact = isContact });

    public Task<(ErrorCode? Error, UserRelation? Relation)> SetBlockedAsync(int ownerUserId, int targetUserId,
        bool isBlocked) =>
        ChangeAsync(ownerUserId, targetUserId, relation => relation with { IsBlocked = isBlocked });

    private Task<(ErrorCode? Error, UserRelation? Relation)> ChangeAsync(int ownerUserId, int targetUserId,
        Func<UserRelation, UserRelation> change) =>
        _logger.GuardAsync<UserRelation>("changing a relation of users", async () =>
        {
            if (ownerUserId == targetUserId)
                return (ErrorCode.CannotTargetSelf, null);
            if (await _users.GetUserAsync(targetUserId) is not { IsSystem: false })
                return (ErrorCode.UserNotFound, null);

            using var changing = await _changes.EnterAsync();
            UserRelation current;
            int count;
            lock (_lock)
            {
                current = Find(ownerUserId, targetUserId) ?? new UserRelation(ownerUserId, targetUserId, false, false);
                count = _relations.TryGetValue(ownerUserId, out var relations) ? relations.Count : 0;
            }

            var changed = change(current);
            if (changed == current)
                return (null, current);
            if (current.IsEmpty && count >= Limits.UserRelationsMaxCount)
                return (ErrorCode.TooManyUserRelations, null);

            await _repository.SaveAsync(changed);
            lock (_lock)
                Keep(changed);
            return (null, changed);
        });

    private UserRelation? Find(int ownerUserId, int targetUserId) =>
        _relations.TryGetValue(ownerUserId, out var relations) ? relations.GetValueOrDefault(targetUserId) : null;

    private void Keep(UserRelation relation)
    {
        if (!_relations.TryGetValue(relation.OwnerUserId, out var relations))
            _relations[relation.OwnerUserId] = relations = new();
        if (relation.IsEmpty)
            relations.Remove(relation.TargetUserId);
        else
            relations[relation.TargetUserId] = relation;
    }

    // The database removes the rows of a deleted user itself
    private void Forget(int userId)
    {
        lock (_lock)
        {
            _relations.Remove(userId);
            foreach (var relations in _relations.Values)
                relations.Remove(userId);
        }
    }
}
