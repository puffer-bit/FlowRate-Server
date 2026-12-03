using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Persistence;
using Server.Application.Abstractions.Security;
using Server.Application.Logging;
using Server.Application.Orchestrator;
using Server.Core.Models.Panel;

namespace Server.Application.Panel;

/// <summary>
/// Accounts and sessions of the control panel. They belong to the server alone: no coordinator, user or role has a
/// say in who gets into the panel.
/// </summary>
public sealed partial class PanelAuthService(
    IPanelAccountRepository accounts,
    IPanelSessionRepository sessions,
    IOrchestratorInstanceRepository orchestratorRepository,
    IOrchestratorInstanceContext orchestratorContext,
    IPasswordHasher passwords,
    ITwoFactorService twoFactor,
    PanelSetup setup,
    PanelLoginThrottle throttle,
    TimeProvider time,
    ILogger<PanelAuthService> logger)
{
    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 128;
    /// <summary>A session that is not used for this long ends.</summary>
    public static readonly TimeSpan IdleLifetime = TimeSpan.FromDays(7);
    /// <summary>No session lasts longer than this, used or not.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SetupTicketLifetime = TimeSpan.FromMinutes(10);
    private const string Issuer = "FlowRate panel";

    private sealed record SetupTicket(Guid AccountId, string Secret, DateTimeOffset ExpiresAt, int Attempts);

    private readonly ConcurrentDictionary<string, SetupTicket> _setupTickets = new();
    private readonly SemaphoreSlim _setupLock = new(1, 1);
    // Compared against when the username is unknown, so a wrong name takes as long as a wrong password
    private readonly Lazy<string> _dummyHash = new(() => passwords.HashPassword(Guid.NewGuid().ToString())!);

    [GeneratedRegex("^[A-Za-z0-9_.-]{3,32}$")]
    private static partial Regex UsernamePattern();

    // First setup

    public async Task<bool> NeedsSetupAsync(CancellationToken ct = default) => await accounts.CountAsync(ct) == 0;

    /// <summary>Creates the first administrator with the code from the server log and signs it in.</summary>
    public async Task<PanelResult<PanelSignIn>> SetUpAsync(string code, string username, string password,
        string? address, string? userAgent, CancellationToken ct = default)
    {
        var addressKey = AddressKey(address);
        if (throttle.RetryAfter(addressKey) != null)
            return PanelResult<PanelSignIn>.Fail("Too many attempts. Try again later.");

        await _setupLock.WaitAsync(ct);
        try
        {
            if (!await NeedsSetupAsync(ct))
                return PanelResult<PanelSignIn>.Fail("The panel is set up already. Log in instead.");
            if (!setup.Check(code))
            {
                throttle.Fail(addressKey);
                return PanelResult<PanelSignIn>.Fail("The setup code is wrong. Copy it from the server log of this start.");
            }

            var created = await CreateAsync(username, password, ct);
            if (!created.Succeeded)
                return PanelResult<PanelSignIn>.Fail(created.Error!);

            setup.Clear();
            throttle.Reset(addressKey);
            logger.LogInformation("Control panel set up: first administrator {Username} created.",
                LogSafe.Value(created.Value!.Username));
            return PanelResult<PanelSignIn>.Ok(await StartSessionAsync(created.Value, address, userAgent, ct));
        }
        finally
        {
            _setupLock.Release();
        }
    }

    // Login

    public async Task<PanelLoginResult> LoginAsync(string username, string password, string? code, string? address,
        string? userAgent, CancellationToken ct = default)
    {
        var keys = new[] { AddressKey(address), UserKey(username) };
        if (throttle.RetryAfter(keys) is { } retryAfter)
            return new(PanelLoginStatus.TooManyAttempts, RetryAfter: retryAfter);

        var account = await accounts.GetByUsernameAsync(username, ct);
        if (!passwords.VerifyPassword(account?.PasswordHash ?? _dummyHash.Value, password) || account == null)
        {
            throttle.Fail(keys);
            return new(PanelLoginStatus.Invalid);
        }

        if (account.HasTwoFactor)
        {
            if (string.IsNullOrWhiteSpace(code))
                return new(PanelLoginStatus.TwoFactorRequired);
            if (!TryTakeCode(account.TwoFactorSecret!, account.LastTwoFactorStep, code, out var step))
            {
                throttle.Fail(keys);
                return new(PanelLoginStatus.InvalidCode);
            }
            account = account with { LastTwoFactorStep = step };
        }
        else if (await RequiresTwoFactorAsync(ct))
        {
            var secret = twoFactor.GenerateSecretKey();
            var ticket = NewToken();
            _setupTickets[ticket] = new SetupTicket(account.Id, secret, time.GetUtcNow() + SetupTicketLifetime, 0);
            RemoveExpiredTickets();
            return new(PanelLoginStatus.TwoFactorSetupRequired, SetupTicket: ticket,
                Offer: new PanelTwoFactorOffer(secret, twoFactor.GetQrCodeUri(account.Username, Issuer, secret)));
        }

        throttle.Reset(keys);
        return new(PanelLoginStatus.SignedIn, await StartSessionAsync(account, address, userAgent, ct));
    }

    /// <summary>Finishes a login that had to set up one-time codes: the first code confirms them.</summary>
    public async Task<PanelLoginResult> CompleteTwoFactorSetupAsync(string ticket, string code, string? address,
        string? userAgent, CancellationToken ct = default)
    {
        if (!_setupTickets.TryGetValue(ticket, out var pending) || pending.ExpiresAt <= time.GetUtcNow())
        {
            _setupTickets.TryRemove(ticket, out _);
            return new(PanelLoginStatus.Invalid);
        }

        if (!TryTakeCode(pending.Secret, null, code, out var step))
        {
            if (pending.Attempts + 1 >= PanelLoginThrottle.MaxFailures)
                _setupTickets.TryRemove(ticket, out _);
            else
                _setupTickets[ticket] = pending with { Attempts = pending.Attempts + 1 };
            return new(PanelLoginStatus.InvalidCode);
        }

        _setupTickets.TryRemove(ticket, out _);
        var account = await accounts.GetAsync(pending.AccountId, ct);
        if (account == null)
            return new(PanelLoginStatus.Invalid);

        account = account with { TwoFactorSecret = pending.Secret, PendingTwoFactorSecret = null, LastTwoFactorStep = step };
        logger.LogInformation("Panel administrator {Username} set up one-time codes at login.", account.Username);
        return new(PanelLoginStatus.SignedIn, await StartSessionAsync(account, address, userAgent, ct));
    }

    /// <summary>The session of a cookie token, kept alive while it is used; null when it is unknown or over.</summary>
    public async Task<PanelIdentity?> AuthenticateAsync(string token, CancellationToken ct = default)
    {
        var session = await sessions.GetByTokenHashAsync(Hash(token), ct);
        var now = time.GetUtcNow();
        if (session == null || session.ExpiresAt <= now)
            return null;

        var account = await accounts.GetAsync(session.AccountId, ct);
        if (account == null)
            return null;

        if (now - session.LastUsedAt >= TouchInterval)
        {
            var expiresAt = Min(now + IdleLifetime, session.CreatedAt + MaxLifetime);
            await sessions.TouchAsync(session.Id, now, expiresAt, ct);
            session = session with { LastUsedAt = now, ExpiresAt = expiresAt };
        }
        return new PanelIdentity(account, session);
    }

    public Task LogoutAsync(PanelIdentity identity, CancellationToken ct = default) =>
        sessions.DeleteAsync(identity.Account.Id, identity.Session.Id, ct);

    // The signed-in account

    public Task<List<PanelSession>> GetSessionsAsync(Guid accountId, CancellationToken ct = default) =>
        sessions.GetByAccountAsync(accountId, ct);

    public Task<bool> EndSessionAsync(Guid accountId, Guid sessionId, CancellationToken ct = default) =>
        sessions.DeleteAsync(accountId, sessionId, ct);

    /// <summary>Changes the password and ends every other session of the account.</summary>
    public async Task<PanelResult> ChangePasswordAsync(PanelIdentity identity, string currentPassword,
        string newPassword, CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(identity.Account.Id, ct);
        if (account == null)
            return PanelResult.Fail("The account no longer exists.");
        if (!passwords.VerifyPassword(account.PasswordHash, currentPassword))
            return PanelResult.Fail("The current password is wrong.");
        if (CheckPassword(newPassword) is { } error)
            return PanelResult.Fail(error);

        await accounts.UpdateAsync(account with { PasswordHash = passwords.HashPassword(newPassword)! }, ct);
        await sessions.DeleteByAccountAsync(account.Id, keep: identity.Session.Id, ct);
        logger.LogInformation("Panel administrator {Username} changed the password.", account.Username);
        return PanelResult.Ok;
    }

    /// <summary>A new secret; codes are on once one made from it is confirmed.</summary>
    public async Task<PanelResult<PanelTwoFactorOffer>> OfferTwoFactorAsync(Guid accountId,
        CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(accountId, ct);
        if (account == null)
            return PanelResult<PanelTwoFactorOffer>.Fail("The account no longer exists.");

        var secret = twoFactor.GenerateSecretKey();
        await accounts.UpdateAsync(account with { PendingTwoFactorSecret = secret }, ct);
        return PanelResult<PanelTwoFactorOffer>.Ok(
            new PanelTwoFactorOffer(secret, twoFactor.GetQrCodeUri(account.Username, Issuer, secret)));
    }

    public async Task<PanelResult> ConfirmTwoFactorAsync(Guid accountId, string code, CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(accountId, ct);
        if (account?.PendingTwoFactorSecret is not { } secret)
            return PanelResult.Fail("Start the setup again.");
        if (!TryTakeCode(secret, null, code, out var step))
            return PanelResult.Fail("The code is wrong. Check the time on the phone and try the next one.");

        await accounts.UpdateAsync(account with
        {
            TwoFactorSecret = secret, PendingTwoFactorSecret = null, LastTwoFactorStep = step
        }, ct);
        logger.LogInformation("Panel administrator {Username} turned on one-time codes.", account.Username);
        return PanelResult.Ok;
    }

    /// <summary>Turns codes off with a current code; not while the server requires them.</summary>
    public async Task<PanelResult> DisableTwoFactorAsync(Guid accountId, string code, CancellationToken ct = default)
    {
        var account = await accounts.GetAsync(accountId, ct);
        if (account?.TwoFactorSecret is not { } secret)
            return PanelResult.Fail("One-time codes are off already.");
        if (await RequiresTwoFactorAsync(ct))
            return PanelResult.Fail("The server requires one-time codes for every administrator.");
        if (!TryTakeCode(secret, account.LastTwoFactorStep, code, out _))
            return PanelResult.Fail("The code is wrong.");

        await accounts.UpdateAsync(account with
        {
            TwoFactorSecret = null, PendingTwoFactorSecret = null, LastTwoFactorStep = null
        }, ct);
        logger.LogInformation("Panel administrator {Username} turned off one-time codes.", account.Username);
        return PanelResult.Ok;
    }

    // Administrators

    public Task<List<PanelAccount>> GetAccountsAsync(CancellationToken ct = default) => accounts.GetAllAsync(ct);

    public async Task<PanelResult<PanelAccount>> AddAccountAsync(PanelIdentity actor, string username, string password,
        CancellationToken ct = default)
    {
        var created = await CreateAsync(username, password, ct);
        if (created.Succeeded)
            logger.LogInformation("Panel administrator {Username} added by {Actor}.", LogSafe.Value(created.Value!.Username),
                LogSafe.Value(actor.Account.Username));
        return created;
    }

    public async Task<PanelResult> RemoveAccountAsync(PanelIdentity actor, Guid accountId,
        CancellationToken ct = default)
    {
        if (accountId == actor.Account.Id)
            return PanelResult.Fail("You cannot remove your own account; another administrator can.");
        var account = await accounts.GetAsync(accountId, ct);
        if (account == null)
            return PanelResult.Fail("There is no such administrator.");

        await accounts.DeleteAsync(accountId, ct);
        logger.LogInformation("Panel administrator {Username} removed by {Actor}.", account.Username,
            actor.Account.Username);
        return PanelResult.Ok;
    }

    // Orchestrator setting

    /// <summary>Read from the database, so it holds from the first request on, before the orchestrator is up.</summary>
    public async Task<bool> RequiresTwoFactorAsync(CancellationToken ct = default) =>
        (await orchestratorRepository.GetAsync(ct))?.PanelRequiresTwoFactor ?? orchestratorContext.PanelRequiresTwoFactor;

    /// <summary>
    /// Turning it on ends the sessions of administrators without codes: they set them up at their next login. Only
    /// an administrator who has codes turns it on.
    /// </summary>
    public async Task<PanelResult> SetRequiresTwoFactorAsync(PanelIdentity actor, bool required,
        CancellationToken ct = default)
    {
        if (required && !actor.Account.HasTwoFactor)
            return PanelResult.Fail("Turn on one-time codes for your own account first.");

        orchestratorContext.PanelRequiresTwoFactor = required;
        if (await orchestratorRepository.GetAsync(ct) is { } model)
            await orchestratorRepository.SaveOrUpdateAsync(model with { PanelRequiresTwoFactor = required }, ct);

        if (required)
            foreach (var account in await accounts.GetAllAsync(ct))
                if (!account.HasTwoFactor)
                    await sessions.DeleteByAccountAsync(account.Id, ct: ct);

        logger.LogInformation("One-time codes for panel administrators {State} by {Actor}.",
            required ? "required" : "made optional", actor.Account.Username);
        return PanelResult.Ok;
    }

    // Helpers

    private async Task<PanelResult<PanelAccount>> CreateAsync(string username, string password, CancellationToken ct)
    {
        username = username.Trim();
        if (!UsernamePattern().IsMatch(username))
            return PanelResult<PanelAccount>.Fail("The username takes 3 to 32 letters, digits, dots, dashes or underscores.");
        if (CheckPassword(password) is { } error)
            return PanelResult<PanelAccount>.Fail(error);

        var account = new PanelAccount
        {
            Id = Guid.NewGuid(),
            Username = username,
            PasswordHash = passwords.HashPassword(password)!,
            CreatedAt = time.GetUtcNow()
        };
        return await accounts.AddAsync(account, ct)
            ? PanelResult<PanelAccount>.Ok(account)
            : PanelResult<PanelAccount>.Fail("This username is taken.");
    }

    private static string? CheckPassword(string password) =>
        password.Length is < MinPasswordLength or > MaxPasswordLength
            ? $"The password takes {MinPasswordLength} to {MaxPasswordLength} characters."
            : null;

    private async Task<PanelSignIn> StartSessionAsync(PanelAccount account, string? address, string? userAgent,
        CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await sessions.DeleteExpiredAsync(now, ct);
        account = account with { LastLoginAt = now };
        await accounts.UpdateAsync(account, ct);

        var token = NewToken();
        var session = new PanelSession
        {
            Id = Guid.NewGuid(),
            AccountId = account.Id,
            TokenHash = Hash(token),
            CreatedAt = now,
            LastUsedAt = now,
            ExpiresAt = now + IdleLifetime,
            Address = Truncate(address, 64),
            UserAgent = Truncate(userAgent, 256)
        };
        await sessions.AddAsync(session, ct);
        return new PanelSignIn(token, session, account);
    }

    private bool TryTakeCode(string secret, long? lastStep, string code, out long step) =>
        twoFactor.ValidateCode(secret, code.Replace(" ", ""), out step) && (lastStep == null || step > lastStep);

    private void RemoveExpiredTickets()
    {
        var now = time.GetUtcNow();
        foreach (var (key, ticket) in _setupTickets)
            if (ticket.ExpiresAt <= now)
                _setupTickets.TryRemove(key, out _);
    }

    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static string AddressKey(string? address) => "address:" + (address ?? "");
    private static string UserKey(string username) => "user:" + PanelAccount.Normalize(username);

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private static string? Truncate(string? value, int length) =>
        value == null ? null : value.Length <= length ? value : value[..length];
}
