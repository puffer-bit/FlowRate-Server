using Server.Application.Abstractions.Persistence;

namespace Server.Application.Coordinator.Authentication;

/// <summary>Gives out the one-time login codes of the users of one coordinator, for the control panel.</summary>
public sealed class LoginCodeIssuer(IUserLoginCodeRepository codes, string coordinatorInstanceId, TimeProvider time)
{
    /// <summary>A new code for the user, good for one device and <see cref="LoginCodes.Lifetime"/>; codes given before
    /// and still unused stop working.</summary>
    public async Task<IssuedLoginCode> IssueAsync(int userId, CancellationToken ct = default)
    {
        var code = LoginCodes.Create();
        var now = time.GetUtcNow();
        var expiresAt = now + LoginCodes.Lifetime;
        await codes.DeleteByUserAsync(coordinatorInstanceId, userId, ct);
        await codes.AddAsync(coordinatorInstanceId, userId, LoginCodes.Hash(code), now, expiresAt, ct);
        return new IssuedLoginCode(code, expiresAt);
    }
}

/// <param name="Code">Shown once; only its hash is kept.</param>
public sealed record IssuedLoginCode(string Code, DateTimeOffset ExpiresAt);
