using System.ComponentModel.DataAnnotations;
using Server.Application.Panel;
using Server.Core.Models.Panel;

namespace Server.Asp.Web.Api.Contracts;

public sealed record PanelAccountDto(Guid Id, string Username, bool HasTwoFactor, DateTimeOffset CreatedAt,
    DateTimeOffset? LastLoginAt);

/// <param name="SetupRequired">No administrator exists yet: the first one is made with the code from the log.</param>
/// <param name="Account">The signed-in administrator, or null.</param>
public sealed record PanelAuthStateDto(bool SetupRequired, PanelAccountDto? Account, bool RequiresTwoFactor);

public sealed record PanelSetupDto(
    [Required, StringLength(32)] string Code,
    [Required, StringLength(32)] string Username,
    [Required, StringLength(PanelAuthService.MaxPasswordLength)] string Password);

public sealed record PanelLoginDto(
    [Required, StringLength(32)] string Username,
    [Required, StringLength(PanelAuthService.MaxPasswordLength)] string Password,
    [StringLength(16)] string? Code = null);

public sealed record PanelTwoFactorSetupLoginDto([Required, StringLength(128)] string Ticket,
    [Required, StringLength(16)] string Code);

public sealed record PanelTwoFactorOfferDto(string Secret, string Uri);

/// <param name="TwoFactorSetup">When codes must be set up first: the secret and the ticket that finishes the login.</param>
public sealed record PanelLoginResponseDto(PanelLoginStatus Status, PanelAccountDto? Account,
    PanelTwoFactorSetupDto? TwoFactorSetup, int? RetryAfterSeconds);

public sealed record PanelTwoFactorSetupDto(string Ticket, string Secret, string Uri);

public sealed record PanelChangePasswordDto(
    [Required, StringLength(PanelAuthService.MaxPasswordLength)] string CurrentPassword,
    [Required, StringLength(PanelAuthService.MaxPasswordLength)] string NewPassword);

public sealed record PanelCodeDto([Required, StringLength(16)] string Code);

public sealed record PanelSessionDto(Guid Id, DateTimeOffset CreatedAt, DateTimeOffset LastUsedAt,
    DateTimeOffset ExpiresAt, string? Address, string? UserAgent, bool IsCurrent);

public sealed record PanelNewAccountDto(
    [Required, StringLength(32)] string Username,
    [Required, StringLength(PanelAuthService.MaxPasswordLength)] string Password);

/// <param name="RequiresTwoFactor">Every administrator logs in with a one-time code as well as the password.</param>
public sealed record PanelSecurityDto(bool RequiresTwoFactor);

public static class PanelAuthContractsMapper
{
    public static PanelAccountDto ToDto(this PanelAccount account) =>
        new(account.Id, account.Username, account.HasTwoFactor, account.CreatedAt, account.LastLoginAt);

    public static PanelSessionDto ToDto(this PanelSession session, Guid currentSessionId) =>
        new(session.Id, session.CreatedAt, session.LastUsedAt, session.ExpiresAt, session.Address, session.UserAgent,
            session.Id == currentSessionId);

    public static PanelTwoFactorOfferDto ToDto(this PanelTwoFactorOffer offer) => new(offer.Secret, offer.Uri);
}
