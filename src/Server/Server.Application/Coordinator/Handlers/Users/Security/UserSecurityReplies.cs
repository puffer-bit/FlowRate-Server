using Shared.Enums;
using Server.Application.Mappers;
using Server.Application.Coordinator.Authentication;
using Shared.Enums.User;
using Shared.Models.DataTransferObjects;

namespace Server.Application.Coordinator.Handlers.Users.Security;

/// <summary>
/// What the handlers of the sender's account security share: the proof, and the state to answer with.
/// </summary>
public sealed class UserSecurityReplies(IUserSecurityService security)
{
    public IUserSecurityService Security => security;

    public Task<bool> IsProvenAsync(int userId, UserSecurityProofDTO? proof) =>
        security.CheckProofAsync(userId, proof?.Password, proof?.TwoFactorCode);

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
