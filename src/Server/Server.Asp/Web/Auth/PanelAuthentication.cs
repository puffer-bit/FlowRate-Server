using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Server.Application.Panel;

namespace Server.Asp.Web.Auth;

/// <summary>Signs panel requests in by the session cookie; everything but logging in needs it.</summary>
public sealed class PanelAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    PanelAuthService auth) : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    public const string Scheme = "Panel";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(PanelCookie.Name, out var token) || string.IsNullOrEmpty(token))
            return AuthenticateResult.NoResult();

        var identity = await auth.AuthenticateAsync(token, Context.RequestAborted);
        if (identity == null)
            return AuthenticateResult.Fail("The panel session is over.");

        Context.Items[typeof(PanelIdentity)] = identity;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, identity.Account.Id.ToString()),
            new Claim(ClaimTypes.Name, identity.Account.Username)
        ], Scheme));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme));
    }
}

/// <summary>The session cookie: only for this host, over HTTPS, out of reach of scripts and other sites.</summary>
public static class PanelCookie
{
    public const string Name = "__Host-flowrate-panel";

    public static void Set(HttpResponse response, PanelSignIn signIn) =>
        response.Cookies.Append(Name, signIn.Token, Options(signIn.Session.CreatedAt + PanelAuthService.MaxLifetime));

    public static void Clear(HttpResponse response) => response.Cookies.Delete(Name, Options(null));

    private static CookieOptions Options(DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        IsEssential = true,
        Expires = expires
    };
}

public static class PanelAuthExtensions
{
    /// <summary>The header every changing panel request carries; a page of another site cannot send it.</summary>
    public const string CsrfHeader = "X-FlowRate-Panel";

    /// <summary>Who the request comes from; only on endpoints that need a signed-in administrator.</summary>
    public static PanelIdentity PanelIdentity(this HttpContext context) =>
        context.Items[typeof(PanelIdentity)] as PanelIdentity
        ?? throw new InvalidOperationException("The request is not signed in to the panel.");

    public static IServiceCollection AddPanelAuthentication(this IServiceCollection services)
    {
        services.AddSingleton<PanelSetup>();
        services.AddSingleton<PanelLoginThrottle>();
        services.AddSingleton<PanelAuthService>();
        services.AddHostedService<PanelSetupAnnouncer>();
        services.AddAuthentication(PanelAuthenticationHandler.Scheme)
            .AddScheme<AuthenticationSchemeOptions, PanelAuthenticationHandler>(PanelAuthenticationHandler.Scheme, null);
        // Every endpoint needs a signed-in administrator unless it says otherwise
        services.AddAuthorization(options => options.FallbackPolicy =
            new AuthorizationPolicyBuilder(PanelAuthenticationHandler.Scheme).RequireAuthenticatedUser().Build());
        return services;
    }

    public static WebApplication UsePanelAuthentication(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (request.Path.StartsWithSegments("/" + PanelRoutes.Api)
                && !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
                && !HttpMethods.IsOptions(request.Method)
                && !request.Headers.ContainsKey(CsrfHeader))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next();
        });
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }
}

/// <summary>Writes the setup code to the log on a start with no panel account.</summary>
public sealed class PanelSetupAnnouncer(PanelSetup setup, ILogger<PanelSetupAnnouncer> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (await setup.PrepareAsync(cancellationToken) is { } code)
            logger.LogWarning("The control panel has no administrator yet. Open the panel and create one with the " +
                "setup code {SetupCode}. The code works until the first administrator exists and changes on every start.",
                code);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
