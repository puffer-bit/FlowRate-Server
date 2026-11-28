using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Server.Application.Abstractions.Persistence;
using Server.Application.Abstractions.Security;
using Server.Application.Orchestrator;
using Server.Application.Panel;
using Server.Core.Models.Orchestrator;
using Server.Core.Models.Panel;
using Xunit;

namespace Server.Application.Tests.Panel;

public sealed class PanelAuthServiceTests
{
    private const string Password = "correct horse battery";
    private const string Address = "192.0.2.10";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
    private readonly FakeAccounts _accounts = new();
    private readonly FakeSessions _sessions = new();
    private readonly Mock<IOrchestratorInstanceRepository> _orchestrator = new();
    private readonly Mock<IOrchestratorInstanceContext> _context = new();
    private readonly Mock<ITwoFactorService> _twoFactor = new();
    private readonly PanelSetup _setup;
    private readonly PanelAuthService _auth;
    private OrchestratorInstanceModel _model = new() { ServerVersion = "1.0" };

    public PanelAuthServiceTests()
    {
        _orchestrator.Setup(o => o.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _model);
        _orchestrator.Setup(o => o.SaveOrUpdateAsync(It.IsAny<OrchestratorInstanceModel>(), It.IsAny<CancellationToken>()))
            .Callback((OrchestratorInstanceModel model, CancellationToken _) => _model = model).Returns(Task.CompletedTask);
        _context.SetupProperty(c => c.PanelRequiresTwoFactor);
        _twoFactor.Setup(t => t.GenerateSecretKey()).Returns("SECRET");
        _twoFactor.Setup(t => t.GetQrCodeUri(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).Returns("otpauth://x");
        // "123456" is the only good code, at a step that grows with the clock
        long step;
        _twoFactor.Setup(t => t.ValidateCode(It.IsAny<string>(), It.IsAny<string>(), out step))
            .Returns(new ValidateCode((string _, string code, out long s) =>
            {
                s = _time.GetUtcNow().ToUnixTimeSeconds() / 30;
                return code == "123456";
            }));
        _setup = new PanelSetup(_accounts);
        _auth = new PanelAuthService(_accounts, _sessions, _orchestrator.Object, _context.Object, new FakeHasher(),
            _twoFactor.Object, _setup, new PanelLoginThrottle(_time), _time, NullLogger<PanelAuthService>.Instance);
    }

    private delegate bool ValidateCode(string secret, string code, out long step);

    private async Task<PanelSignIn> SetUpAsync(string username = "admin")
    {
        var code = (await _setup.PrepareAsync())!;
        var result = await _auth.SetUpAsync(code, username, Password, Address, "test");
        Assert.True(result.Succeeded, result.Error);
        return result.Value!;
    }

    [Fact]
    public async Task Setup_NeedsTheCodeFromTheLog_AndWorksOnlyOnce()
    {
        var code = (await _setup.PrepareAsync())!;
        Assert.Matches(new Regex("^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$"), code);

        Assert.False((await _auth.SetUpAsync("AAAA-AAAA-AAAA", "admin", Password, Address, null)).Succeeded);
        var signIn = (await _auth.SetUpAsync(code.ToLowerInvariant(), "admin", Password, Address, null)).Value!;

        Assert.Equal("admin", signIn.Account.Username);
        Assert.NotNull(await _auth.AuthenticateAsync(signIn.Token));
        Assert.False(await _auth.NeedsSetupAsync());
        Assert.False((await _auth.SetUpAsync(code, "second", Password, Address, null)).Succeeded);
        Assert.Null(await _setup.PrepareAsync());
    }

    [Fact]
    public async Task Login_WithThePassword_StartsASession_WhoseTokenIsNotStored()
    {
        await SetUpAsync();

        var result = await _auth.LoginAsync("ADMIN", Password, null, Address, "test");

        Assert.Equal(PanelLoginStatus.SignedIn, result.Status);
        var identity = await _auth.AuthenticateAsync(result.SignIn!.Token);
        Assert.Equal("admin", identity!.Account.Username);
        Assert.DoesNotContain(_sessions.All, session => session.TokenHash.SequenceEqual(System.Text.Encoding.UTF8.GetBytes(result.SignIn.Token)));
        Assert.Null(await _auth.AuthenticateAsync("forged"));
    }

    [Fact]
    public async Task WrongPasswords_LockTheUsernameAndAddress_ForAWhile()
    {
        await SetUpAsync();
        for (var i = 0; i < PanelLoginThrottle.MaxFailures; i++)
            Assert.Equal(PanelLoginStatus.Invalid, (await _auth.LoginAsync("admin", "wrong password!", null, Address, null)).Status);

        Assert.Equal(PanelLoginStatus.TooManyAttempts, (await _auth.LoginAsync("admin", Password, null, Address, null)).Status);
        Assert.Equal(PanelLoginStatus.TooManyAttempts, (await _auth.LoginAsync("admin", Password, null, "198.51.100.1", null)).Status);

        _time.Advance(PanelLoginThrottle.LockTime + TimeSpan.FromSeconds(1));
        Assert.Equal(PanelLoginStatus.SignedIn, (await _auth.LoginAsync("admin", Password, null, Address, null)).Status);
    }

    [Fact]
    public async Task Codes_AreAskedFor_OnceTurnedOn_AndEachWorksOnce()
    {
        var signIn = await SetUpAsync();
        await _auth.OfferTwoFactorAsync(signIn.Account.Id);
        Assert.True((await _auth.ConfirmTwoFactorAsync(signIn.Account.Id, "123456")).Succeeded);

        Assert.Equal(PanelLoginStatus.TwoFactorRequired, (await _auth.LoginAsync("admin", Password, null, Address, null)).Status);
        Assert.Equal(PanelLoginStatus.InvalidCode, (await _auth.LoginAsync("admin", Password, "000000", Address, null)).Status);
        // The step of the confirmation is used up
        Assert.Equal(PanelLoginStatus.InvalidCode, (await _auth.LoginAsync("admin", Password, "123456", Address, null)).Status);

        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(PanelLoginStatus.SignedIn, (await _auth.LoginAsync("admin", Password, "123456", Address, null)).Status);
    }

    [Fact]
    public async Task Requiring_Codes_SignsOutThoseWithout_AndTheySetThemUpAtLogin()
    {
        var admin = await SetUpAsync();
        var other = (await _auth.AddAccountAsync(new PanelIdentity(admin.Account, admin.Session), "other", Password)).Value!;
        var otherSession = (await _auth.LoginAsync("other", Password, null, Address, null)).SignIn!;
        var adminIdentity = (await _auth.AuthenticateAsync(admin.Token))!;

        Assert.False((await _auth.SetRequiresTwoFactorAsync(adminIdentity, true)).Succeeded);
        await _auth.OfferTwoFactorAsync(admin.Account.Id);
        await _auth.ConfirmTwoFactorAsync(admin.Account.Id, "123456");
        adminIdentity = (await _auth.AuthenticateAsync(admin.Token))!;
        Assert.True((await _auth.SetRequiresTwoFactorAsync(adminIdentity, true)).Succeeded);

        Assert.True(_model.PanelRequiresTwoFactor);
        Assert.Null(await _auth.AuthenticateAsync(otherSession.Token));
        Assert.NotNull(await _auth.AuthenticateAsync(admin.Token));

        var login = await _auth.LoginAsync("other", Password, null, Address, null);
        Assert.Equal(PanelLoginStatus.TwoFactorSetupRequired, login.Status);
        Assert.Equal(PanelLoginStatus.InvalidCode,
            (await _auth.CompleteTwoFactorSetupAsync(login.SetupTicket!, "000000", Address, null)).Status);
        var done = await _auth.CompleteTwoFactorSetupAsync(login.SetupTicket!, "123456", Address, null);
        Assert.Equal(PanelLoginStatus.SignedIn, done.Status);
        Assert.True((await _accounts.GetAsync(other.Id))!.HasTwoFactor);
        Assert.False((await _auth.DisableTwoFactorAsync(other.Id, "123456")).Succeeded);
    }

    [Fact]
    public async Task Sessions_EndWhenIdle_AndNeverOutliveTheirMaximum()
    {
        var signIn = await SetUpAsync();

        _time.Advance(PanelAuthService.IdleLifetime - TimeSpan.FromMinutes(1));
        Assert.NotNull(await _auth.AuthenticateAsync(signIn.Token));
        _time.Advance(PanelAuthService.IdleLifetime - TimeSpan.FromMinutes(1));
        Assert.NotNull(await _auth.AuthenticateAsync(signIn.Token));

        for (var i = 0; i < 5; i++)
        {
            _time.Advance(PanelAuthService.IdleLifetime - TimeSpan.FromMinutes(1));
            await _auth.AuthenticateAsync(signIn.Token);
        }
        Assert.Null(await _auth.AuthenticateAsync(signIn.Token));

        var fresh = (await _auth.LoginAsync("admin", Password, null, Address, null)).SignIn!;
        _time.Advance(PanelAuthService.IdleLifetime + TimeSpan.FromMinutes(1));
        Assert.Null(await _auth.AuthenticateAsync(fresh.Token));
    }

    [Fact]
    public async Task PasswordChange_SignsOutOtherBrowsers_AndAdministratorsCannotRemoveThemselves()
    {
        var first = await SetUpAsync();
        var second = (await _auth.LoginAsync("admin", Password, null, Address, null)).SignIn!;
        var identity = (await _auth.AuthenticateAsync(first.Token))!;

        Assert.False((await _auth.ChangePasswordAsync(identity, "wrong password!", "a new password")).Succeeded);
        Assert.False((await _auth.ChangePasswordAsync(identity, Password, "short")).Succeeded);
        Assert.True((await _auth.ChangePasswordAsync(identity, Password, "a new password")).Succeeded);

        Assert.NotNull(await _auth.AuthenticateAsync(first.Token));
        Assert.Null(await _auth.AuthenticateAsync(second.Token));
        Assert.False((await _auth.RemoveAccountAsync(identity, identity.Account.Id)).Succeeded);
        Assert.Equal(PanelLoginStatus.SignedIn, (await _auth.LoginAsync("admin", "a new password", null, Address, null)).Status);
    }

    private sealed class FakeHasher : IPasswordHasher
    {
        public string? HashPassword(string? rawPassword) => rawPassword == null ? null : "hash:" + rawPassword;
        public bool VerifyPassword(string? hashedPassword, string? rawPassword) => hashedPassword == "hash:" + rawPassword;
    }

    private sealed class FakeAccounts : IPanelAccountRepository
    {
        private readonly List<PanelAccount> _all = [];

        public Task<int> CountAsync(CancellationToken ct = default) => Task.FromResult(_all.Count);
        public Task<List<PanelAccount>> GetAllAsync(CancellationToken ct = default) => Task.FromResult(_all.ToList());
        public Task<PanelAccount?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(_all.FirstOrDefault(a => a.Id == id));
        public Task<PanelAccount?> GetByUsernameAsync(string username, CancellationToken ct = default) =>
            Task.FromResult(_all.FirstOrDefault(a => PanelAccount.Normalize(a.Username) == PanelAccount.Normalize(username)));

        public Task<bool> AddAsync(PanelAccount account, CancellationToken ct = default)
        {
            if (_all.Any(a => PanelAccount.Normalize(a.Username) == PanelAccount.Normalize(account.Username)))
                return Task.FromResult(false);
            _all.Add(account);
            return Task.FromResult(true);
        }

        public Task UpdateAsync(PanelAccount account, CancellationToken ct = default)
        {
            var index = _all.FindIndex(a => a.Id == account.Id);
            if (index >= 0) _all[index] = account with { Username = _all[index].Username, CreatedAt = _all[index].CreatedAt };
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => Task.FromResult(_all.RemoveAll(a => a.Id == id) > 0);
        public Task DeleteAllAsync(CancellationToken ct = default) { _all.Clear(); return Task.CompletedTask; }
    }

    private sealed class FakeSessions : IPanelSessionRepository
    {
        public readonly List<PanelSession> All = [];

        public Task AddAsync(PanelSession session, CancellationToken ct = default) { All.Add(session); return Task.CompletedTask; }
        public Task<PanelSession?> GetByTokenHashAsync(byte[] tokenHash, CancellationToken ct = default) =>
            Task.FromResult(All.FirstOrDefault(s => s.TokenHash.SequenceEqual(tokenHash)));
        public Task<List<PanelSession>> GetByAccountAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(All.Where(s => s.AccountId == accountId).ToList());

        public Task TouchAsync(Guid id, DateTimeOffset lastUsedAt, DateTimeOffset expiresAt, CancellationToken ct = default)
        {
            var index = All.FindIndex(s => s.Id == id);
            if (index >= 0) All[index] = All[index] with { LastUsedAt = lastUsedAt, ExpiresAt = expiresAt };
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(Guid accountId, Guid id, CancellationToken ct = default) =>
            Task.FromResult(All.RemoveAll(s => s.Id == id && s.AccountId == accountId) > 0);
        public Task DeleteByAccountAsync(Guid accountId, Guid? keep = null, CancellationToken ct = default)
        {
            All.RemoveAll(s => s.AccountId == accountId && s.Id != keep);
            return Task.CompletedTask;
        }
        public Task DeleteExpiredAsync(DateTimeOffset now, CancellationToken ct = default)
        {
            All.RemoveAll(s => s.ExpiresAt <= now);
            return Task.CompletedTask;
        }
    }
}
