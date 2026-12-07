using Server.Asp.Web.Realtime;
using Server.Asp.Web.Auth;
using Server.Asp.Web.Realtime.Sse;

namespace Server.Asp.Web;

public static class PanelExtensions
{
    /// <summary>The panel's change stream and everything that feeds it.</summary>
    public static IServiceCollection AddPanel(this IServiceCollection services)
    {
        services.AddPanelSse();
        services.AddHostedService<OrchestratorPanelEvents>();
        services.AddHostedService<CoordinatorSettingsPanelEvents>();
        services.AddHostedService<SfuNodePanelEvents>();
        return services;
    }

    /// <summary>The panel's API, its change stream and the single-page app itself.</summary>
    public static WebApplication MapPanel(this WebApplication app)
    {
        // The browser client lies in the same web root but belongs to the coordinators, on their own ports
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/app"))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
            return next(context);
        });
        // The app itself is open: it asks for a login before it shows anything
        app.UseStaticFiles();
        app.UsePanelAuthentication();
        app.MapControllers();
        app.MapPanelSse();

        // The panel's own router handles the paths under it
        app.MapGet("/", () => Results.Redirect(PanelRoutes.App)).ExcludeFromDescription().AllowAnonymous();
        app.MapFallbackToFile("panel/{**path:nonfile}", "panel/index.html").AllowAnonymous();
        return app;
    }
}
