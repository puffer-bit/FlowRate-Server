using Server.Application.Abstractions.Push;
using Server.Core.Models.Coordinator.Settings;
using Server.Networking;
using Shared.Enums;
using System.ComponentModel.DataAnnotations;

namespace Server.Asp.Web.Api.Contracts;

/// <summary>Stored settings of a coordinator. The server password is never returned, only whether there is one.</summary>
/// <param name="Revision">Grows with every saved change; send it back with the change made from these settings.</param>
public sealed record CoordinatorSettingsDto(
    string Id,
    long Revision,
    string Name,
    bool IsDefault,
    string Ip,
    int Port,
    bool IsPasswordProtected,
    int MaxOnlineUsers,
    int MaxUsers,
    MotdSettingsDto Motd,
    AccessListSettingsDto AccessList,
    HeartbeatSettingsDto Heartbeat,
    MediaSettingsDto Media,
    UploadSettingsDto Uploads,
    RateLimitSettingsDto RateLimits,
    IReadOnlyList<int> SfuNodeIds,
    int MaxBots = 0,
    bool AreLinkPreviewsEnabled = true,
    ProxySettingsDto? Proxy = null,
    PushTransport PushTransport = PushTransport.None,
    string? PublicHost = null,
    bool IsWebClientEnabled = false);

/// <summary>The browser client in this build of the server, which coordinators serve at /app when turned on.</summary>
/// <param name="IsInstalled">False when the image was built without one: turning it on serves nothing.</param>
/// <param name="Version">The version of the client; null when it does not say.</param>
public sealed record WebClientDto(bool IsInstalled, string? Version);

/// <summary>
/// The SOCKS5 proxy of a coordinator's outgoing requests and the route of each service. The password is never
/// returned, only whether there is one.
/// </summary>
public sealed record ProxySettingsDto(
    string? Host,
    int Port,
    string? Username,
    bool HasPassword,
    bool RemoteDns,
    ProxyRoute LinkPreviews,
    ProxyRoute PushFcm,
    ProxyRoute PushRelay);

/// <summary>Basic credentials; leave both empty to connect without authentication.</summary>
public class SfuCredentialsDto : IValidatableObject
{
    [StringLength(256)] public string? Username { get; init; }
    [StringLength(4096)] public string? Password { get; init; }

    public virtual IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var username = Username?.Trim() ?? string.Empty;
        if (username.Contains(':'))
            yield return new ValidationResult("The username cannot contain a colon.", [nameof(Username)]);
        if ((username.Length == 0) != string.IsNullOrEmpty(Password))
            yield return new ValidationResult("Provide both username and password, or leave both empty.", [nameof(Username), nameof(Password)]);
    }
}

/// <summary>Connection settings for a new node in the global SFU pool.</summary>
public sealed class CreateSfuNodeDto : SfuCredentialsDto
{
    [Required, StringLength(100)] public string Name { get; init; } = string.Empty;
    [Required, StringLength(253)] public string Host { get; init; } = string.Empty;
    [Range(1, 65535)] public int Port { get; init; }
    public bool IsSecured { get; init; }

    public override IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var error in base.Validate(validationContext))
            yield return error;
        var hostType = Uri.CheckHostName(Host.Trim());
        if (hostType is not (UriHostNameType.Dns or UriHostNameType.IPv4))
            yield return new ValidationResult("Enter a hostname or IPv4 address without a scheme or port.", [nameof(Host)]);
    }
}

/// <summary>A node of the global SFU pool a coordinator can be given. Credentials are left out.</summary>
/// <param name="Status">How the orchestrator's connection to the node is doing; null for a disabled node.</param>
public sealed record SfuNodeDto(int Id, string Name, string Host, int Port, bool IsSecured, bool IsEnabled,
    SfuNodeStatusDto? Status);

/// <param name="PingMs">Round trip of the last answered ping; null while the node does not answer.</param>
/// <param name="Error">Why the node is not connected, if known.</param>
public sealed record SfuNodeStatusDto(
    SFUNodeConnectionState State,
    double? PingMs,
    DateTimeOffset? LastPingAtUtc,
    DateTimeOffset StateChangedAtUtc,
    string? Error,
    int? SessionCount,
    int? WorkerCount);

/// <summary>
/// The whole new settings of a coordinator. A changed address or port restarts it, which disconnects its users;
/// everything else is applied while it runs. The values are checked by the server, the same way for the panel
/// and for the clients, and refused ones come back as validation problems by field.
/// </summary>
public sealed class UpdateCoordinatorSettingsDto
{
    /// <summary>
    /// The revision the change was made from. When the settings changed since, nothing is saved and the answer
    /// is 409 Conflict.
    /// </summary>
    public long ExpectedRevision { get; init; }

    [Required]
    public string Name { get; init; } = string.Empty;

    [Required]
    public string Ip { get; init; } = string.Empty;

    public int Port { get; init; }

    /// <summary>
    /// The domain or IP users reach the coordinator by, for login links and ACME certificates. Empty clears it, null
    /// keeps the current one.
    /// </summary>
    [StringLength(253)]
    public string? PublicHost { get; init; }

    /// <summary>Sets a new server password. Null keeps the current one.</summary>
    public string? NewPassword { get; init; }

    /// <summary>Lets users in without a server password.</summary>
    public bool RemovePassword { get; init; }

    public int MaxOnlineUsers { get; init; }

    public int MaxUsers { get; init; }

    /// <summary>How many bots may be made, 0 for none; null keeps the current limit.</summary>
    public int? MaxBots { get; init; }

    [Required]
    public MotdSettingsDto Motd { get; init; } = new();

    [Required]
    public AccessListSettingsDto AccessList { get; init; } = new();

    [Required]
    public HeartbeatSettingsDto Heartbeat { get; init; } = new();

    [Required]
    public MediaSettingsDto Media { get; init; } = new();

    [Required]
    public UploadSettingsDto Uploads { get; init; } = new();

    [Required]
    public RateLimitSettingsDto RateLimits { get; init; } = new();

    [Required]
    public IReadOnlyList<int> SfuNodeIds { get; init; } = [];

    /// <summary>Links in messages get previews; null keeps the current choice.</summary>
    public bool? AreLinkPreviewsEnabled { get; init; }

    /// <summary>The coordinator serves the browser client at /app; null keeps the current choice.</summary>
    public bool? IsWebClientEnabled { get; init; }

    /// <summary>The proxy of outgoing requests; null keeps the current one.</summary>
    public UpdateProxySettingsDto? Proxy { get; init; }
}

/// <summary>
/// A new proxy and the routes through it. An empty host means no proxy; every service must then go straight.
/// </summary>
public class UpdateProxySettingsDto
{
    [StringLength(253)] public string? Host { get; init; }
    public int Port { get; init; }

    /// <summary>Empty to connect without credentials, which drops the password too.</summary>
    [StringLength(255)] public string? Username { get; init; }

    /// <summary>Sets a new password. Null keeps the current one.</summary>
    [StringLength(255)] public string? NewPassword { get; init; }

    public bool RemovePassword { get; init; }

    /// <summary>Link previews send the proxy host names to look up; their addresses are then not checked.</summary>
    public bool RemoteDns { get; init; }

    public ProxyRoute LinkPreviews { get; init; }
    public ProxyRoute PushFcm { get; init; }
    public ProxyRoute PushRelay { get; init; }
}

/// <summary>
/// Tries one service of a coordinator under a proxy that need not be saved yet. Without a new password the saved
/// one is used, as long as the username is the saved one.
/// </summary>
public sealed class ProxyCheckRequestDto : UpdateProxySettingsDto
{
    public ProxyService Service { get; init; }

    /// <summary>The route to try, whatever the service is set to.</summary>
    public ProxyRoute Route { get; init; }

    /// <summary>For link previews: the page to fetch; https://example.com by default.</summary>
    [StringLength(2048)] public string? Url { get; init; }
}

/// <param name="Route">The way the last request went; null when none was sent.</param>
/// <param name="Detail">What came back, such as the title of the page.</param>
/// <param name="Error">Why it failed.</param>
public sealed record ProxyCheckDto(bool Success, HttpRoute? Route, double ElapsedMs, string? Detail, string? Error);

/// <summary>
/// The values a new coordinator starts with, for the sections of the settings that have them. Name, address, user
/// limits, access, proxy and SFU nodes are the choice of each coordinator and have none.
/// </summary>
public sealed record CoordinatorSettingsDefaultsDto(
    HeartbeatSettingsDto Heartbeat,
    MediaSettingsDto Media,
    UploadSettingsDto Uploads,
    RateLimitSettingsDto RateLimits,
    int MaxBots);

public sealed class MotdSettingsDto
{
    public bool IsEnabled { get; init; }
    public string? Text { get; init; }
}

public sealed class AccessListSettingsDto
{
    /// <summary>When not empty, only these IPs may connect.</summary>
    public IReadOnlyList<string> AllowedIps { get; init; } = [];
}

public sealed class HeartbeatSettingsDto
{
    public int IntervalSeconds { get; init; }
    public int TimeoutSeconds { get; init; }
}

public sealed class MediaSettingsDto
{
    public long MaxFileSizeBytes { get; init; }

    /// <summary>0 leaves the storage unlimited.</summary>
    public long StorageQuotaBytes { get; init; }

    /// <summary>The longest side clients reduce images to when they compress them.</summary>
    public int ImageMaxSide { get; init; } = CoordinatorMediaSettings.DefaultImageMaxSide;

    /// <summary>The JPEG or WebP quality of compressed images.</summary>
    public int ImageQuality { get; init; } = CoordinatorMediaSettings.DefaultImageQuality;

    /// <summary>Images may go uncompressed; otherwise none larger than <see cref="ImageMaxSide"/> is taken.</summary>
    public bool AllowOriginalImages { get; init; } = true;

    /// <summary>The shorter side clients reduce videos to when they compress them, like 720 for 720p.</summary>
    public int VideoMaxSide { get; init; } = CoordinatorMediaSettings.DefaultVideoMaxSide;

    /// <summary>Videos may go uncompressed; otherwise only an MP4 within <see cref="VideoMaxSide"/> and its bitrate is taken.</summary>
    public bool AllowOriginalVideos { get; init; } = true;
}

/// <summary>Uploads not attached to a message yet, and the tokens media requests carry.</summary>
public sealed class UploadSettingsDto
{
    /// <summary>How many uploads one user may keep before attaching them to a message.</summary>
    public int MaxUnattachedPerUser { get; init; }

    /// <summary>How long an upload not attached to a message is kept.</summary>
    public int UnattachedLifetimeHours { get; init; }

    /// <summary>How long a token for media requests stays valid.</summary>
    public int TokenLifetimeMinutes { get; init; }
}

/// <summary>At most <see cref="Count"/> requests per <see cref="PeriodSeconds"/>.</summary>
public sealed class RequestRateDto
{
    public int Count { get; init; }
    public double PeriodSeconds { get; init; }
}

/// <summary>
/// How many requests and connections the coordinator takes from one client. Every request falls into one group
/// and also counts against <see cref="Global"/>.
/// </summary>
public sealed class RateLimitSettingsDto
{
    /// <summary>Every request of one connection.</summary>
    [Required] public RequestRateDto Global { get; init; } = new();

    /// <summary>Logins from one IP address, over all its connections.</summary>
    [Required] public RequestRateDto AuthenticationPerIp { get; init; } = new();

    [Required] public RequestRateDto SessionManagement { get; init; } = new();
    [Required] public RequestRateDto SessionLayout { get; init; } = new();
    [Required] public RequestRateDto SessionMedia { get; init; } = new();
    [Required] public RequestRateDto MicrophoneMute { get; init; } = new();
    [Required] public RequestRateDto InboundResume { get; init; } = new();
    [Required] public RequestRateDto Moderation { get; init; } = new();
    [Required] public RequestRateDto ChatWrite { get; init; } = new();
    [Required] public RequestRateDto ChatRead { get; init; } = new();
    [Required] public RequestRateDto PushRegistration { get; init; } = new();
    [Required] public RequestRateDto MediaToken { get; init; } = new();

    /// <summary>Every request of no other group.</summary>
    [Required] public RequestRateDto Query { get; init; } = new();

    [Required] public RequestRateDto Heartbeat { get; init; } = new();

    /// <summary>A connection that has this many requests refused within the window is closed.</summary>
    public int MaxRejectionsPerWindow { get; init; }
    public int RejectionWindowSeconds { get; init; }

    /// <summary>How many connections one IP address may keep open.</summary>
    public int MaxConnectionsPerIp { get; init; }
}
