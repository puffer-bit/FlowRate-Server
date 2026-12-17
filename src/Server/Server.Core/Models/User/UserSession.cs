using Shared.Enums.Auth;

namespace Server.Core.Models.User;

/// <summary>
/// A device of a user's account. The device logs in by signing a challenge with its key, until it goes unused for its
/// lifetime or is removed.
/// </summary>
/// <param name="PublicKey">The P-256 key of the device (SubjectPublicKeyInfo).</param>
/// <param name="IsTemporary">Not remembered by the client: it ends after a day without a login.</param>
/// <param name="AddedBy">How the device was added to the account.</param>
public sealed record UserSession(
    Guid Id,
    string CoordinatorInstanceId,
    int UserId,
    string DeviceName,
    string DevicePlatform,
    string AppVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastUsedAt,
    DateTimeOffset ExpiresAt,
    string? LastAddress,
    byte[]? PublicKey = null,
    bool IsTemporary = false,
    DeviceLoginMethod AddedBy = DeviceLoginMethod.Legacy);
