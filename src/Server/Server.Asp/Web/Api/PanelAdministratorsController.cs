using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Asp.Web.Api.Contracts;
using Server.Application.Panel;
using Server.Asp.Web.Auth;

namespace Server.Asp.Web.Api;

/// <summary>Who may use the control panel, and the orchestrator setting that requires one-time codes for all.</summary>
[ApiController]
[Authorize]
[Route(PanelRoutes.Api)]
[Produces("application/json")]
public class PanelAdministratorsController(PanelAuthService auth) : ControllerBase
{
    [HttpGet("administrators")]
    public async Task<List<PanelAccountDto>> GetAll(CancellationToken ct) =>
        (await auth.GetAccountsAsync(ct)).Select(account => account.ToDto()).ToList();

    [HttpPost("administrators")]
    [ProducesResponseType<PanelAccountDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PanelAccountDto>> Add(PanelNewAccountDto request, CancellationToken ct)
    {
        var result = await auth.AddAccountAsync(HttpContext.PanelIdentity(), request.Username, request.Password, ct);
        return result.Succeeded
            ? result.Value!.ToDto()
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Error);
    }

    /// <summary>Removes another administrator and signs out its browsers.</summary>
    [HttpDelete("administrators/{accountId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Remove(Guid accountId, CancellationToken ct)
    {
        var result = await auth.RemoveAccountAsync(HttpContext.PanelIdentity(), accountId, ct);
        return result.Succeeded ? NoContent() : Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Error);
    }

    [HttpGet("security")]
    public async Task<PanelSecurityDto> GetSecurity(CancellationToken ct) =>
        new(await auth.RequiresTwoFactorAsync(ct));

    /// <summary>Requiring codes signs out every administrator who has none; they set them up at the next login.</summary>
    [HttpPut("security")]
    [ProducesResponseType<PanelSecurityDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PanelSecurityDto>> SetSecurity(PanelSecurityDto request, CancellationToken ct)
    {
        var result = await auth.SetRequiresTwoFactorAsync(HttpContext.PanelIdentity(), request.RequiresTwoFactor, ct);
        return result.Succeeded
            ? new PanelSecurityDto(request.RequiresTwoFactor)
            : Problem(statusCode: StatusCodes.Status400BadRequest, title: result.Error);
    }
}
