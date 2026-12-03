using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Application.Coordinator.Authentication;
using Server.Application.Orchestrator.Control;
using Server.Asp.Web.Api.Contracts;

namespace Server.Asp.Web.Api;

/// <summary>
/// Passwords, one-time codes and passkeys of a coordinator user, for the browser control panel. The panel sets
/// them up and takes them away when a user lost a device; users then log in with them. Changes go through the
/// running coordinator; a stopped one is only read.
/// </summary>
[Authorize]
[ApiController]
[Route(PanelRoutes.Coordinator + "/users/{userId:int}/security")]
[Produces("application/json")]
public class UserSecurityController(ICoordinatorControl control) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<UserSecurityDto>> Get(string id, int userId, CancellationToken ct)
    {
        var overview = await control.GetUserSecurityAsync(id, userId, ct);
        return overview == null ? NotFound() : ToDto(overview);
    }

    /// <summary>Sets the password, or removes it when it is null.</summary>
    [HttpPut("password")]
    [ProducesResponseType<UserSecurityDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UserSecurityDto>> SetPassword(string id, int userId, SetPasswordDto password,
        CancellationToken ct) =>
        control.UserSecurityOf(id) is { } security
            ? await AnswerAsync(security, userId, await security.SetPasswordAsync(userId, password.Password, ct), ct)
            : NotRunning();

    /// <summary>Offers a new one-time code secret; it is used once a code made from it is confirmed.</summary>
    [HttpPost("two-factor")]
    [ProducesResponseType<TwoFactorOfferDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<TwoFactorOfferDto>> OfferTwoFactor(string id, int userId, CancellationToken ct)
    {
        if (control.UserSecurityOf(id) is not { } security)
            return NotRunning();
        var (status, offer) = await security.OfferTwoFactorAsync(userId, ct);
        return status == UserSecurityStatus.Done ? new TwoFactorOfferDto(offer!.Secret, offer.Uri) : Failure(status);
    }

    [HttpPost("two-factor/confirm")]
    [ProducesResponseType<UserSecurityDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UserSecurityDto>> EnableTwoFactor(string id, int userId, TwoFactorCodeDto code,
        CancellationToken ct) =>
        control.UserSecurityOf(id) is { } security
            ? await AnswerAsync(security, userId, await security.EnableTwoFactorAsync(userId, code.Code, ct), ct)
            : NotRunning();

    [HttpDelete("two-factor")]
    [ProducesResponseType<UserSecurityDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<UserSecurityDto>> DisableTwoFactor(string id, int userId, CancellationToken ct) =>
        control.UserSecurityOf(id) is { } security
            ? await AnswerAsync(security, userId, await security.DisableTwoFactorAsync(userId, ct), ct)
            : NotRunning();

    /// <summary>Options for navigator.credentials.create, as the browser takes them (base64url binary values).</summary>
    [HttpPost("passkeys/options")]
    [ProducesResponseType<object>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> BeginPasskeyRegistration(string id, int userId, CancellationToken ct)
    {
        if (control.UserSecurityOf(id) is not { } security)
            return NotRunning();
        var (status, options) = await security.BeginPasskeyRegistrationAsync(userId, ct);
        return status == UserSecurityStatus.Done ? Content(options!, "application/json") : Failure(status);
    }

    [HttpPost("passkeys")]
    [ProducesResponseType<UserSecurityDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<UserSecurityDto>> RegisterPasskey(string id, int userId,
        RegisterPasskeyDto passkey, CancellationToken ct)
    {
        if (passkey.Credential.ValueKind != JsonValueKind.Object)
            return Failure(UserSecurityStatus.Refused);
        if (control.UserSecurityOf(id) is not { } security)
            return NotRunning();

        return await AnswerAsync(security, userId, await security.RegisterPasskeyAsync(userId, passkey.Label,
            passkey.Credential.GetRawText(), ct), ct);
    }

    [HttpDelete("passkeys/{passkeyId:int}")]
    [ProducesResponseType<UserSecurityDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<UserSecurityDto>> DeletePasskey(string id, int userId, int passkeyId,
        CancellationToken ct) =>
        control.UserSecurityOf(id) is { } security
            ? await AnswerAsync(security, userId, await security.DeletePasskeyAsync(userId, passkeyId, ct), ct)
            : NotRunning();

    // Changes answer with what the user has now, so the panel shows it without another request
    private async Task<ActionResult<UserSecurityDto>> AnswerAsync(IUserSecurityService security, int userId,
        UserSecurityStatus status, CancellationToken ct)
    {
        if (status != UserSecurityStatus.Done)
            return Failure(status);
        var overview = await security.GetAsync(userId, ct);
        return overview == null ? NotFound() : ToDto(overview);
    }

    private ObjectResult NotRunning() => Problem(statusCode: StatusCodes.Status409Conflict,
        title: "Start the coordinator before changing how users log in.",
        type: PanelProblems.CoordinatorNotRunning);

    private static UserSecurityDto ToDto(UserSecurityOverview overview) => new(
        overview.Data.IsPasswordEnabled,
        overview.Data.IsTwoFactorEnabled,
        overview.Data.IsTwoFactorPending,
        overview.PasskeysAvailable,
        overview.Passkeys
            .Select(key => new PasskeyDto(key.Id, key.Label, key.CreatedAt, key.LastUsedAt, key.IsEnabled))
            .ToList());

    private ObjectResult Failure(UserSecurityStatus status) => status switch
    {
        UserSecurityStatus.UserNotFound => Problem(statusCode: StatusCodes.Status404NotFound,
            title: "The coordinator has no such user."),
        UserSecurityStatus.PasskeyNotFound => Problem(statusCode: StatusCodes.Status404NotFound,
            title: "The user has no such passkey."),
        UserSecurityStatus.Refused => Problem(statusCode: StatusCodes.Status400BadRequest,
            title: "The code or the passkey does not hold.",
            detail: "Check the clock of the device with the authenticator app, or try the passkey again."),
        UserSecurityStatus.Unavailable => Problem(statusCode: StatusCodes.Status409Conflict,
            title: "Passkeys are not set up on this server.",
            detail: "Set Fido2:RelyingPartyId to the domain the server is reached by."),
        _ => Problem(statusCode: StatusCodes.Status400BadRequest,
            title: "That cannot be done now.",
            detail: "Passwords are 8 to 128 characters. A new one-time code secret needs the codes disabled first, " +
                    "and a passkey needs fresh options: start again.")
    };
}
