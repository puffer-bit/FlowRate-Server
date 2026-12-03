using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Application.Panel;
using Server.Asp.Web.Api.Contracts;
using Server.Asp.Web.Auth;

namespace Server.Asp.Web.Api;

/// <summary>The signed-in administrator's own account: password, one-time codes and signed-in browsers.</summary>
[Authorize]
[ApiController]
[Route(PanelRoutes.Api + "/account")]
[Produces("application/json")]
public class PanelAccountController(PanelAuthService auth) : ControllerBase
{
    private PanelIdentity Identity => HttpContext.PanelIdentity();

    [HttpGet]
    public PanelAccountDto Get() => Identity.Account.ToDto();

    /// <summary>Changes the password; every other browser of the account is signed out.</summary>
    [HttpPut("password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ChangePassword(PanelChangePasswordDto request, CancellationToken ct) =>
        Answer(await auth.ChangePasswordAsync(Identity, request.CurrentPassword, request.NewPassword, ct));

    /// <summary>A new secret; codes are on once one made from it is confirmed.</summary>
    [HttpPost("two-factor")]
    [ProducesResponseType<PanelTwoFactorOfferDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PanelTwoFactorOfferDto>> OfferTwoFactor(CancellationToken ct)
    {
        var result = await auth.OfferTwoFactorAsync(Identity.Account.Id, ct);
        return result.Succeeded
            ? result.Value!.ToDto()
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Error);
    }

    [HttpPost("two-factor/confirm")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ConfirmTwoFactor(PanelCodeDto request, CancellationToken ct) =>
        Answer(await auth.ConfirmTwoFactorAsync(Identity.Account.Id, request.Code, ct));

    /// <summary>Turns codes off with a current code; not while the server requires them.</summary>
    [HttpPost("two-factor/disable")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> DisableTwoFactor(PanelCodeDto request, CancellationToken ct) =>
        Answer(await auth.DisableTwoFactorAsync(Identity.Account.Id, request.Code, ct));

    /// <summary>The signed-in browsers of the account, the latest used first.</summary>
    [HttpGet("sessions")]
    public async Task<List<PanelSessionDto>> GetSessions(CancellationToken ct) =>
        (await auth.GetSessionsAsync(Identity.Account.Id, ct))
        .Select(session => session.ToDto(Identity.Session.Id)).ToList();

    [HttpDelete("sessions/{sessionId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> EndSession(Guid sessionId, CancellationToken ct)
    {
        if (!await auth.EndSessionAsync(Identity.Account.Id, sessionId, ct))
            return NotFound();
        if (sessionId == Identity.Session.Id)
            PanelCookie.Clear(Response);
        return NoContent();
    }

    private IActionResult Answer(PanelResult result) => result.Succeeded
        ? NoContent()
        : Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Error);
}
