using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Application.Panel;
using Server.Asp.Web.Api.Contracts;
using Server.Asp.Web.Auth;

namespace Server.Asp.Web.Api;

/// <summary>Setting the panel up, logging in and out. The only panel endpoints open without a session.</summary>
[ApiController]
[AllowAnonymous]
[Route(PanelRoutes.Api + "/auth")]
[Produces("application/json")]
public class PanelAuthController(PanelAuthService auth) : ControllerBase
{
    [HttpGet("state")]
    public async Task<PanelAuthStateDto> GetState(CancellationToken ct)
    {
        var identity = HttpContext.Items[typeof(PanelIdentity)] as PanelIdentity;
        return new PanelAuthStateDto(await auth.NeedsSetupAsync(ct), identity?.Account.ToDto(),
            await auth.RequiresTwoFactorAsync(ct));
    }

    /// <summary>Creates the first administrator with the setup code from the server log, and signs it in.</summary>
    [HttpPost("setup")]
    [ProducesResponseType<PanelAccountDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PanelAccountDto>> SetUp(PanelSetupDto request, CancellationToken ct)
    {
        var result = await auth.SetUpAsync(request.Code, request.Username, request.Password, Address, UserAgent, ct);
        if (!result.Succeeded)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Error);

        PanelCookie.Set(Response, result.Value!);
        return result.Value!.Account.ToDto();
    }

    /// <summary>
    /// Answers with what comes next: signed in, a code wanted, codes to set up first, or why it failed.
    /// </summary>
    [HttpPost("login")]
    public async Task<PanelLoginResponseDto> Login(PanelLoginDto request, CancellationToken ct) =>
        Answer(await auth.LoginAsync(request.Username, request.Password, request.Code, Address, UserAgent, ct));

    /// <summary>Finishes a login that had to set up one-time codes, with the first code.</summary>
    [HttpPost("login/two-factor-setup")]
    public async Task<PanelLoginResponseDto> CompleteTwoFactorSetup(PanelTwoFactorSetupLoginDto request,
        CancellationToken ct) =>
        Answer(await auth.CompleteTwoFactorSetupAsync(request.Ticket, request.Code, Address, UserAgent, ct));

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (HttpContext.Items[typeof(PanelIdentity)] is PanelIdentity identity)
            await auth.LogoutAsync(identity, ct);
        PanelCookie.Clear(Response);
        return NoContent();
    }

    private PanelLoginResponseDto Answer(PanelLoginResult result)
    {
        if (result.SignIn is { } signIn)
            PanelCookie.Set(Response, signIn);
        var setup = result.SetupTicket is { } ticket && result.Offer is { } offer
            ? new PanelTwoFactorSetupDto(ticket, offer.Secret, offer.Uri)
            : null;
        return new PanelLoginResponseDto(result.Status, result.SignIn?.Account.ToDto(), setup,
            result.RetryAfter is { } retry ? (int)Math.Ceiling(retry.TotalSeconds) : null);
    }

    private string? Address => HttpContext.Connection.RemoteIpAddress?.ToString();
    private string? UserAgent => Request.Headers.UserAgent.ToString() is { Length: > 0 } agent ? agent : null;
}
