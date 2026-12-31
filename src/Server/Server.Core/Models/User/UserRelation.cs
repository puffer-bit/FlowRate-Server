namespace Server.Core.Models.User;

/// <summary>What one user keeps about another: a contact, a blocked user, or a contact that is blocked for now.</summary>
public sealed record UserRelation(int OwnerUserId, int TargetUserId, bool IsContact, bool IsBlocked)
{
    /// <summary>Nothing is kept about the other user, so there is no row for it.</summary>
    public bool IsEmpty => !IsContact && !IsBlocked;
}
