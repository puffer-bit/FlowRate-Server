using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Server.Application.Orchestrator.Control;
using Server.Asp.Web.Api;
using Shared.Enums;

namespace Server.Asp.Tests.Web.Api;

public class UserAccountControllerTests
{
    private readonly Mock<ICoordinatorControl> _control = new();

    private async Task<IActionResult> Delete(ControlResult result)
    {
        _control.Setup(c => c.DeleteUserAsync("coordinator", 7)).ReturnsAsync(result);
        return await new UserAccountController(_control.Object, NullLogger<UserAccountController>.Instance)
            .Delete("coordinator", 7);
    }

    [Fact]
    public async Task DeletedUser_IsNoContent() =>
        Assert.IsType<NoContentResult>(await Delete(new ControlResult(true)));

    [Fact]
    public async Task UnknownUser_IsNotFound() =>
        Assert.IsType<NotFoundResult>(await Delete(new ControlResult(true, ErrorCode.UserNotFound)));

    [Fact]
    public async Task StoppedCoordinator_IsAConflict() =>
        Assert.Equal(409, Assert.IsType<ObjectResult>(await Delete(ControlResult.NotRunning)).StatusCode);
}
