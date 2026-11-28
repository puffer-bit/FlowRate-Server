namespace Server.Core.Models.Panel;

/// <summary>An administrator of the control panel; independent of every coordinator.</summary>
public sealed record PanelAccount
{
    public required Guid Id { get; init; }
    public required string Username { get; init; }
    public required string PasswordHash { get; init; }
    public string? TwoFactorSecret { get; init; }
    public string? PendingTwoFactorSecret { get; init; }
    public long? LastTwoFactorStep { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? LastLoginAt { get; init; }

    public bool HasTwoFactor => TwoFactorSecret != null;

    public static string Normalize(string username) => username.Trim().ToLowerInvariant();
}

/// <summary>A signed-in browser of a panel account.</summary>
public sealed record PanelSession
{
    public required Guid Id { get; init; }
    public required Guid AccountId { get; init; }
    public required byte[] TokenHash { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset LastUsedAt { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    public string? Address { get; init; }
    public string? UserAgent { get; init; }
}
