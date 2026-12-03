using Server.Core.Models.Panel;

namespace Server.Application.Panel;

public enum PanelLoginStatus
{
    SignedIn,
    /// <summary>Wrong username or password.</summary>
    Invalid,
    /// <summary>The account has one-time codes: the same login again, with a code.</summary>
    TwoFactorRequired,
    /// <summary>The code was wrong.</summary>
    InvalidCode,
    /// <summary>Codes are required and the account has none yet: it sets them up with the ticket to finish.</summary>
    TwoFactorSetupRequired,
    TooManyAttempts
}

public sealed record PanelLoginResult(
    PanelLoginStatus Status,
    PanelSignIn? SignIn = null,
    PanelTwoFactorOffer? Offer = null,
    string? SetupTicket = null,
    TimeSpan? RetryAfter = null);

/// <summary>A new session: the token goes to the browser once, only its hash is stored.</summary>
public sealed record PanelSignIn(string Token, PanelSession Session, PanelAccount Account);

/// <summary>A TOTP secret for the authenticator app, with the otpauth:// URI its QR code holds.</summary>
public sealed record PanelTwoFactorOffer(string Secret, string Uri);

/// <summary>Who a request comes from.</summary>
public sealed record PanelIdentity(PanelAccount Account, PanelSession Session);

/// <summary>A change that was made, or why it was not.</summary>
public sealed record PanelResult(string? Error = null)
{
    public bool Succeeded => Error == null;
    public static readonly PanelResult Ok = new();
    public static PanelResult Fail(string error) => new(error);
}

public sealed record PanelResult<T>(T? Value, string? Error = null)
{
    public bool Succeeded => Error == null;
    public static PanelResult<T> Ok(T value) => new(value);
    public static PanelResult<T> Fail(string error) => new(default, error);
}
