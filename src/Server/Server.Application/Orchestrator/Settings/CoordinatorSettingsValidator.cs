using System.Net;
using System.Text;
using Server.Core.Models.Coordinator.Settings;
using Shared.Validation;

namespace Server.Application.Orchestrator.Settings;

/// <summary>
/// The rules every editor of coordinator settings is held to. Errors are keyed by the field they belong to,
/// as named in <see cref="CoordinatorSettingsFields"/>.
/// </summary>
public static class CoordinatorSettingsValidator
{
    private const int MaxHeartbeatSeconds = 3600;

    private const int MaxProxyHostLength = 253;
    private const int MaxProxyCredentialBytes = 255;

    /// <param name="currentProxy">The saved proxy, whose password a change may keep.</param>
    public static IReadOnlyDictionary<string, string[]> Validate(CoordinatorSettingsChange change,
        IReadOnlySet<int> knownSfuNodeIds, CoordinatorProxySettings? currentProxy = null)
    {
        var errors = new Errors();

        if (string.IsNullOrWhiteSpace(change.Name))
            errors.Add(CoordinatorSettingsFields.Name, "The name cannot be empty.");
        else if (change.Name.Trim().Length > Limits.CoordinatorNameMaxLength)
            errors.Add(CoordinatorSettingsFields.Name,
                $"The name cannot be longer than {Limits.CoordinatorNameMaxLength} characters.");

        if (!IPAddress.TryParse(change.Ip, out _))
            errors.Add(CoordinatorSettingsFields.Ip, $"'{change.Ip}' is not a valid IP address.");
        ValidatePort(errors, CoordinatorSettingsFields.Port, change.Port);
        if (!string.IsNullOrWhiteSpace(change.PublicHost) && !IsPublicHost(change.PublicHost.Trim()))
            errors.Add(CoordinatorSettingsFields.PublicHost,
                $"'{change.PublicHost.Trim()}' is not an IP address or a domain (no scheme or port).");

        if (change.RemovePassword && change.NewPassword != null)
            errors.Add(CoordinatorSettingsFields.NewPassword, "Either set a new password or remove it, not both.");
        else if (change.NewPassword is { Length: 0 })
            errors.Add(CoordinatorSettingsFields.NewPassword, "The password cannot be empty; remove it instead.");
        else if (change.NewPassword?.Length > Limits.PasswordMaxLength)
            errors.Add(CoordinatorSettingsFields.NewPassword,
                $"The password cannot be longer than {Limits.PasswordMaxLength} characters.");

        if (change.MaxOnlineUsers < 1)
            errors.Add(CoordinatorSettingsFields.MaxOnlineUsers, "At least one user must be let online.");
        if (change.MaxUsers < 1)
            errors.Add(CoordinatorSettingsFields.MaxUsers, "At least one user must be let register.");
        else if (change.MaxOnlineUsers > change.MaxUsers)
            errors.Add(CoordinatorSettingsFields.MaxOnlineUsers,
                "More users cannot be online than may be registered.");

        if (change.MaxBots < 0)
            errors.Add(CoordinatorSettingsFields.MaxBots, "The bot limit cannot be negative.");

        if (change.MotdText?.Length > Limits.MOTDTextMaxLength)
            errors.Add(CoordinatorSettingsFields.MotdText,
                $"The message cannot be longer than {Limits.MOTDTextMaxLength} characters.");

        ValidateIps(errors, CoordinatorSettingsFields.AllowedIps, change.AllowedIps);

        if (change.HeartbeatIntervalSeconds is < 1 or > MaxHeartbeatSeconds)
            errors.Add(CoordinatorSettingsFields.HeartbeatInterval,
                $"The interval must be from 1 to {MaxHeartbeatSeconds} seconds.");
        if (change.HeartbeatTimeoutSeconds is < 1 or > MaxHeartbeatSeconds)
            errors.Add(CoordinatorSettingsFields.HeartbeatTimeout,
                $"The timeout must be from 1 to {MaxHeartbeatSeconds} seconds.");
        else if (change.HeartbeatTimeoutSeconds <= change.HeartbeatIntervalSeconds)
            errors.Add(CoordinatorSettingsFields.HeartbeatTimeout, "The timeout must be longer than the interval.");

        if (change.MaxFileSizeBytes < 1)
            errors.Add(CoordinatorSettingsFields.MaxFileSize, "The largest file must be at least one byte.");
        if (change.StorageQuotaBytes < 0)
            errors.Add(CoordinatorSettingsFields.StorageQuota, "The quota cannot be negative; 0 leaves it unlimited.");
        if (change.ImageMaxSide is < Limits.ChatImageCompressedSideMin or > Limits.ChatImageMaxSide)
            errors.Add(CoordinatorSettingsFields.ImageMaxSide,
                $"The side of compressed images must be from {Limits.ChatImageCompressedSideMin} to {Limits.ChatImageMaxSide} pixels.");
        if (change.ImageQuality is < Limits.ChatImageQualityMin or > Limits.ChatImageQualityMax)
            errors.Add(CoordinatorSettingsFields.ImageQuality,
                $"The quality of compressed images must be from {Limits.ChatImageQualityMin} to {Limits.ChatImageQualityMax}.");
        if (change.VideoMaxSide is < Limits.ChatVideoCompressedSideMin or > Limits.ChatVideoCompressedSideMax)
            errors.Add(CoordinatorSettingsFields.VideoMaxSide,
                $"The side of compressed videos must be from {Limits.ChatVideoCompressedSideMin} to {Limits.ChatVideoCompressedSideMax} pixels.");

        ValidateUploads(errors, change);
        ValidateRateLimits(errors, change.RateLimits);

        foreach (var unknownId in change.SfuNodeIds.Where(id => !knownSfuNodeIds.Contains(id)).Distinct())
            errors.Add(CoordinatorSettingsFields.SfuNodeIds, $"There is no SFU node {unknownId}.");

        if (change.Proxy != null)
            ValidateProxy(errors, change.Proxy, currentProxy ?? CoordinatorProxySettings.Disabled);

        return errors.ToDictionary();
    }

    /// <summary>The proxy alone, as when it is tried out before saving.</summary>
    public static IReadOnlyDictionary<string, string[]> ValidateProxy(ProxyChange proxy, CoordinatorProxySettings current)
    {
        var errors = new Errors();
        ValidateProxy(errors, proxy, current);
        return errors.ToDictionary();
    }

    private static void ValidateProxy(Errors errors, ProxyChange proxy, CoordinatorProxySettings current)
    {
        if (proxy.HasHost)
        {
            var host = proxy.Host!.Trim();
            if (host.Length > MaxProxyHostLength
                || Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
                errors.Add(CoordinatorSettingsFields.ProxyHost,
                    "Enter a host name or an IP address without a scheme or port.");
            ValidatePort(errors, CoordinatorSettingsFields.ProxyPort, proxy.Port);
        }

        if (proxy.RemovePassword && proxy.NewPassword != null)
            errors.Add(CoordinatorSettingsFields.ProxyNewPassword, "Either set a new password or remove it, not both.");
        else if (proxy.NewPassword is { Length: 0 })
            errors.Add(CoordinatorSettingsFields.ProxyNewPassword, "The password cannot be empty; remove it instead.");
        else if (proxy.NewPassword != null && Encoding.UTF8.GetByteCount(proxy.NewPassword) > MaxProxyCredentialBytes)
            errors.Add(CoordinatorSettingsFields.ProxyNewPassword,
                $"The password cannot be longer than {MaxProxyCredentialBytes} bytes.");

        var username = proxy.Username?.Trim();
        if (!string.IsNullOrEmpty(username))
        {
            if (Encoding.UTF8.GetByteCount(username) > MaxProxyCredentialBytes)
                errors.Add(CoordinatorSettingsFields.ProxyUsername,
                    $"The username cannot be longer than {MaxProxyCredentialBytes} bytes.");
            var password = proxy.RemovePassword ? null : proxy.NewPassword ?? current.Password;
            if (string.IsNullOrEmpty(password))
                errors.Add(CoordinatorSettingsFields.ProxyNewPassword, "A username needs a password.");
        }
        else if (proxy.NewPassword is { Length: > 0 })
            errors.Add(CoordinatorSettingsFields.ProxyUsername, "A password needs a username.");

        foreach (var (field, route) in new[]
                 {
                     (CoordinatorSettingsFields.ProxyLinkPreviews, proxy.LinkPreviews),
                     (CoordinatorSettingsFields.ProxyPushFcm, proxy.PushFcm),
                     (CoordinatorSettingsFields.ProxyPushRelay, proxy.PushRelay)
                 })
        {
            if (!Enum.IsDefined(route))
                errors.Add(field, "Unknown route.");
            else if (route != ProxyRoute.Off && !proxy.HasHost)
                errors.Add(field, "Set up the proxy first, or keep this service straight.");
        }
    }

    private static void ValidateUploads(Errors errors, CoordinatorSettingsChange change)
    {
        if (change.MaxUnattachedUploadsPerUser is < 1 or > Limits.UnattachedUploadsMaxCount)
            errors.Add(CoordinatorSettingsFields.MaxUnattachedUploads,
                $"The number must be from 1 to {Limits.UnattachedUploadsMaxCount}.");
        if (change.UnattachedUploadLifetimeHours is < 1 or > Limits.UnattachedUploadLifetimeMaxHours)
            errors.Add(CoordinatorSettingsFields.UnattachedUploadLifetime,
                $"The lifetime must be from 1 to {Limits.UnattachedUploadLifetimeMaxHours} hours.");
        if (change.MediaTokenLifetimeMinutes is < 1 or > Limits.MediaTokenLifetimeMaxMinutes)
            errors.Add(CoordinatorSettingsFields.MediaTokenLifetime,
                $"The lifetime must be from 1 to {Limits.MediaTokenLifetimeMaxMinutes} minutes.");
    }

    private static void ValidateRateLimits(Errors errors, RateLimitsChange limits)
    {
        foreach (var (name, rate) in limits.Rates)
        {
            var field = CoordinatorSettingsFields.RateLimit(name);
            if (rate.Count is < 1 or > Limits.RequestRateCountMax)
                errors.Add($"{field}.Count", $"The count must be from 1 to {Limits.RequestRateCountMax}.");
            if (!(rate.PeriodSeconds >= Limits.RequestRatePeriodMinSeconds
                  && rate.PeriodSeconds <= Limits.RequestRatePeriodMaxSeconds))
                errors.Add($"{field}.PeriodSeconds",
                    $"The period must be from {Limits.RequestRatePeriodMinSeconds} to {Limits.RequestRatePeriodMaxSeconds} seconds.");
        }

        if (limits.MaxRejectionsPerWindow is < 1 or > Limits.RequestRejectionsMax)
            errors.Add(CoordinatorSettingsFields.RateLimit(nameof(limits.MaxRejectionsPerWindow)),
                $"The number must be from 1 to {Limits.RequestRejectionsMax}.");
        if (limits.RejectionWindowSeconds is < 1 or > Limits.RequestRejectionWindowMaxSeconds)
            errors.Add(CoordinatorSettingsFields.RateLimit(nameof(limits.RejectionWindowSeconds)),
                $"The window must be from 1 to {Limits.RequestRejectionWindowMaxSeconds} seconds.");
        if (limits.MaxConnectionsPerIp is < 1 or > Limits.ConnectionsPerIpMax)
            errors.Add(CoordinatorSettingsFields.RateLimit(nameof(limits.MaxConnectionsPerIp)),
                $"The number must be from 1 to {Limits.ConnectionsPerIpMax}.");
    }

    /// <summary>An IP address or a domain name, without a scheme, a port or a path.</summary>
    public static bool IsPublicHost(string host) =>
        host.Length <= 253
        && Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;

    private static void ValidatePort(Errors errors, string field, int port)
    {
        if (port is < 1 or > ushort.MaxValue)
            errors.Add(field, $"The port must be from 1 to {ushort.MaxValue}.");
    }

    private static void ValidateIps(Errors errors, string field, IReadOnlyList<string> ips)
    {
        if (ips.Count > Limits.IpListMaxCount)
            errors.Add(field, $"The list cannot hold more than {Limits.IpListMaxCount} addresses.");

        foreach (var ip in ips.Where(ip => !IPAddress.TryParse(ip, out _)))
            errors.Add(field, $"'{ip}' is not a valid IP address.");
    }

    private sealed class Errors
    {
        private readonly Dictionary<string, List<string>> _errors = new();

        public void Add(string field, string message)
        {
            if (!_errors.TryGetValue(field, out var messages))
                _errors[field] = messages = [];
            messages.Add(message);
        }

        public IReadOnlyDictionary<string, string[]> ToDictionary() =>
            _errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
    }
}

/// <summary>
/// Names of the fields validation errors are reported for; the panel puts each message next to its field.
/// </summary>
public static class CoordinatorSettingsFields
{
    public const string Name = "Name";
    public const string Ip = "Ip";
    public const string Port = "Port";
    public const string PublicHost = "PublicHost";
    public const string NewPassword = "NewPassword";
    public const string MaxOnlineUsers = "MaxOnlineUsers";
    public const string MaxUsers = "MaxUsers";
    public const string MaxBots = "MaxBots";
    public const string MotdText = "Motd.Text";
    public const string AllowedIps = "AccessList.AllowedIps";
    public const string HeartbeatInterval = "Heartbeat.IntervalSeconds";
    public const string HeartbeatTimeout = "Heartbeat.TimeoutSeconds";
    public const string MaxFileSize = "Media.MaxFileSizeBytes";
    public const string StorageQuota = "Media.StorageQuotaBytes";
    public const string ImageMaxSide = "Media.ImageMaxSide";
    public const string ImageQuality = "Media.ImageQuality";
    public const string VideoMaxSide = "Media.VideoMaxSide";
    public const string MaxUnattachedUploads = "Uploads.MaxUnattachedPerUser";
    public const string UnattachedUploadLifetime = "Uploads.UnattachedLifetimeHours";
    public const string MediaTokenLifetime = "Uploads.TokenLifetimeMinutes";
    public const string SfuNodeIds = "SfuNodeIds";
    public const string ProxyHost = "Proxy.Host";
    public const string ProxyPort = "Proxy.Port";
    public const string ProxyUsername = "Proxy.Username";
    public const string ProxyNewPassword = "Proxy.NewPassword";
    public const string ProxyLinkPreviews = "Proxy.LinkPreviews";
    public const string ProxyPushFcm = "Proxy.PushFcm";
    public const string ProxyPushRelay = "Proxy.PushRelay";

    /// <summary>A field of the rate limits, as "RateLimits.ChatWrite"; a rate adds ".Count" or ".PeriodSeconds".</summary>
    public static string RateLimit(string name) => $"RateLimits.{name}";
}
