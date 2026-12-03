using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Server.Asp.Web.Api;

namespace Server.Asp.Tests.Web.Api;

public class PanelAuthorizationTests
{
    // The fallback policy already asks every endpoint for a signed-in administrator; each controller still says
    // whether it wants one, so the rule stays visible in the code and a new controller cannot leave it out
    [Fact]
    public void EveryPanelController_SaysWhetherItNeedsAnAdministrator()
    {
        var controllers = typeof(RolesController).Assembly.GetTypes()
            .Where(type => type is { IsAbstract: false, IsClass: true } && type.IsSubclassOf(typeof(ControllerBase)))
            .ToList();

        Assert.NotEmpty(controllers);
        Assert.All(controllers, controller => Assert.True(
            controller.GetCustomAttribute<AuthorizeAttribute>() != null ||
            controller.GetCustomAttribute<AllowAnonymousAttribute>() != null,
            $"{controller.Name} has neither [Authorize] nor [AllowAnonymous]"));
    }
}
