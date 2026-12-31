using Server.Core.Models.User;
using Shared.Enums;

namespace Server.Application.Coordinator.Users;

/// <summary>
/// The contacts and the blocked users of every user of a coordinator. Kept in memory whole, as every message, call
/// and push notification asks who blocked whom.
/// </summary>
public interface IUserRelations
{
    Task LoadAsync();

    /// <summary>What the user keeps about others.</summary>
    IReadOnlyList<UserRelation> Of(int ownerUserId);

    /// <summary>Whether <paramref name="ownerUserId"/> blocked <paramref name="targetUserId"/>.</summary>
    bool IsBlocked(int ownerUserId, int targetUserId);

    Task<(ErrorCode? Error, UserRelation? Relation)> SetContactAsync(int ownerUserId, int targetUserId, bool isContact);
    Task<(ErrorCode? Error, UserRelation? Relation)> SetBlockedAsync(int ownerUserId, int targetUserId, bool isBlocked);
}

public static class UserRelationsExtensions
{
    /// <summary>Whether either of the two blocked the other.</summary>
    public static bool IsBlockedBetween(this IUserRelations relations, int userId, int otherUserId) =>
        relations.IsBlocked(userId, otherUserId) || relations.IsBlocked(otherUserId, userId);
}
