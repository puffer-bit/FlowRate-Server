using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Application.Orchestrator.Control;
using Shared.Enums;

namespace Server.Asp.Web.Api;

/// <summary>The account of a coordinator user as a whole, for the browser control panel.</summary>
[Authorize]
[ApiController]
[Route(PanelRoutes.Coordinator + "/users/{userId:int}")]
[Produces("application/json")]
public class UserAccountController(ICoordinatorControl control, ILogger<UserAccountController> logger) : ControllerBase
{
    /// <summary>
    /// Deletes the account for good: its name, avatar, devices, ways to log in and roles. The messages stay, without
    /// the name. A connected user is disconnected.
    /// </summary>
    [HttpDelete]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Delete(string id, int userId)
    {
        var result = await control.DeleteUserAsync(id, userId);
        if (!result.IsRunning)
            return Problem(statusCode: 409, title: "Start the coordinator before deleting a user.",
                type: PanelProblems.CoordinatorNotRunning);

        switch (result.Error)
        {
            case null:
                logger.LogInformation("The panel deleted user {UserId} of coordinator {CoordinatorId}.", userId, id);
                return NoContent();
            // The system user counts as none here
            case ErrorCode.UserNotFound:
                return NotFound();
            default:
                return Problem(statusCode: 400, title: "The user was not deleted.");
        }
    }
}
