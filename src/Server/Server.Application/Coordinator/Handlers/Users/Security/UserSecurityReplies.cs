using Shared.Enums;
using Server.Application.Mappers;
using Server.Application.Coordinator.Authentication;
using Shared.Enums.User;
using Shared.Models.DataTransferObjects;

namespace Server.Application.Coordinator.Handlers.Users.Security;

/// <summary>
/// What the handlers of the sender's account security share: the proof, and the state to answer with. Wrong proofs
/// count against the account like wrong logins, so a device that is not the user's cannot guess the password.
/// </summary>
public sealed class UserSecurityReplies(IUserSecurityService security, AccountProofThrottle? throttle = null)
{
    private readonly AccountProofThrottle _throttle = throttle ?? new AccountProofThrottle();

    public IUserSecurityService Security => security;

    public async Task<bool> IsProvenAsync(int userId, UserSecurityProofDTO? proof)
    {
        if (_throttle.IsLocked(userId))
            return false;

        if (await security.CheckProofAsync(userId, proof?.Password, proof?.TwoFactorCode))
        {
            _throttle.Reset(userId);
            return true;
        }

        _throttle.Fail(userId);
        return false;
    }

    /// <summary>The result of a change, with what the user has now when it was made.</summary>
    public async Task<(ErrorCode? Result, UserSecurityDTO? Security)> AfterAsync(int userId,
        UserSecurityStatus status)
    {
        if (status != UserSecurityStatus.Done)
            return (status.ToResult(), null);

        var overview = await security.GetAsync(userId);
        return overview == null
            ? (ErrorCode.Internal, null)
            : (null, overview.ToDto());
    }
}
