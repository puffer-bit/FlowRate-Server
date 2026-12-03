using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Application.Orchestrator.Control;
using Server.Application.Orchestrator.Settings;
using Server.Core.Models.User;
using Shared.Enums;
using Shared.Enums.User;
using Shared.Models.DataTransferObjects;
using Shared.Models.Requests.Coordinator;
using Shared.Validation;

namespace Server.Asp.Web.Api;

[Authorize]
[ApiController]
[Route(PanelRoutes.Coordinator + "/bans")]
public class BansController(ICoordinatorControl control, ICoordinatorSettingsService settings) : ControllerBase
{
    public record CreateBan([Range(1, int.MaxValue)] int UserId, BanKind Kind,
        [StringLength(Limits.BanReasonMaxLength)] string? Reason = null, DateTimeOffset? ExpiresAt = null,
        [StringLength(Limits.IpAddressMaxLength)] string? Address = null);

    [HttpGet]
    public async Task<ActionResult<List<BanDTO>>> Get(string id)
    {
        if (await settings.GetAsync(id) == null) return NotFound();
        return await control.GetBansAsync(id);
    }

    [HttpPost]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Create(string id, CreateBan ban) =>
        Answer(await control.BanAsync(id, UserModel.SystemUserId,
            new CoordinatorBanRequest(ban.UserId, ban.Kind, ban.Reason, ban.ExpiresAt, ban.Address)));

    [HttpDelete("{banId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Revoke(string id, Guid banId) =>
        Answer(await control.RevokeBanAsync(id, UserModel.SystemUserId, banId));

    private IActionResult Answer(ControlResult result) => result.Error switch
    {
        _ when !result.IsRunning => Problem(statusCode: 409, title: "Start the coordinator before changing bans.",
            type: PanelProblems.CoordinatorNotRunning),
        null => NoContent(),
        ErrorCode.UserNotFound or ErrorCode.BanNotFound => NotFound(),
        ErrorCode.Conflict => Problem(statusCode: 409, title: "An active ban for this target already exists."),
        ErrorCode.InsufficientPermissions or ErrorCode.CannotTargetSelf => Problem(statusCode: 403, title: "This target cannot be banned."),
        _ => Problem(statusCode: 400, title: "Supply an account or IP ban, an optional reason (up to 1000 characters) and a future UTC expiry or no expiry.")
    };
}
