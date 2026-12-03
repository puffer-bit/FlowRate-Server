using System.ComponentModel.DataAnnotations;

namespace Server.Database.Entities;

/// <summary>
/// An administrator of the control panel. Panel accounts belong to the server, not to a coordinator: no coordinator
/// user, role or device has anything to do with them.
/// </summary>
public class PanelAccountEntity
{
    public Guid Id { get; set; }

    [MaxLength(32)]
    public required string Username { get; set; }

    /// <summary>The username in lower case, unique, for logins that ignore case.</summary>
    [MaxLength(32)]
    public required string NormalizedUsername { get; set; }

    [MaxLength(256)]
    public required string PasswordHash { get; set; }

    /// <summary>The TOTP secret, Base32, once codes are confirmed; null while they are off.</summary>
    [MaxLength(64)]
    public string? TwoFactorSecret { get; set; }

    /// <summary>A secret offered but not confirmed yet.</summary>
    [MaxLength(64)]
    public string? PendingTwoFactorSecret { get; set; }

    /// <summary>The time step of the last code accepted, so the same code cannot be used twice.</summary>
    public long? LastTwoFactorStep { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }
}

/// <summary>A signed-in browser of a panel account; only the hash of its cookie token is kept.</summary>
public class PanelSessionEntity
{
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    [MaxLength(32)]
    public required byte[] TokenHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastUsedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    [MaxLength(64)]
    public string? Address { get; set; }

    [MaxLength(256)]
    public string? UserAgent { get; set; }
}
