using System.Collections.Immutable;

namespace Server.Core.Models.HybridSession;

/// <summary>Who may draw on the screen a peer shares, as its client set it. Replaced whole, so it is read without the session lock.</summary>
public sealed record ScreenDrawing(bool IsAllowed, ImmutableHashSet<int> ForbiddenUserIds)
{
    public static readonly ScreenDrawing Off = new(false, ImmutableHashSet<int>.Empty);

    public bool IsAllowedFor(int userId) => IsAllowed && !ForbiddenUserIds.Contains(userId);
}
