using Server.Application.Abstractions.Push;
using Server.Application.Abstractions.Sfu;
using Server.Application.Orchestrator.Settings;
using Server.Asp.Web.Api.Contracts;
using Server.Core.Models.Coordinator;
using Server.Core.Models.Coordinator.Settings;
using Server.Core.Models.Orchestrator;

namespace Server.Asp.Web.Api;

public static class CoordinatorSettingsContractsMapper
{
    public static CoordinatorSettingsDto ToSettingsDto(this CoordinatorInstanceModel model,
        PushTransport pushTransport = PushTransport.None) => new(
        model.Id,
        model.Revision,
        model.Name,
        model.IsDefault,
        model.Ip,
        model.Port,
        !string.IsNullOrEmpty(model.PasswordHash),
        model.MaxOnlineUsers,
        model.MaxUsers,
        new MotdSettingsDto { IsEnabled = model.Motd.IsEnabled, Text = model.Motd.Text },
        new AccessListSettingsDto { AllowedIps = model.AccessList.AllowedIps },
        model.Heartbeat.ToDto(),
        model.Media.ToDto(),
        model.Uploads.ToDto(),
        model.RateLimits.ToDto(),
        model.SfuNodeIds,
        model.MaxBots,
        model.AreLinkPreviewsEnabled,
        model.Proxy.ToDto(),
        pushTransport,
        model.PublicHost,
        model.IsWebClientEnabled);

    /// <summary>The values a new coordinator starts with, for the panel to reset sections of a form to.</summary>
    public static CoordinatorSettingsDefaultsDto DefaultsDto { get; } = new(
        CoordinatorHeartbeatSettings.Default.ToDto(),
        CoordinatorMediaSettings.Default.ToDto(),
        CoordinatorUploadSettings.Default.ToDto(),
        CoordinatorRateLimitSettings.Default.ToDto(),
        CoordinatorInstanceModel.DefaultMaxBots);

    public static HeartbeatSettingsDto ToDto(this CoordinatorHeartbeatSettings heartbeat) => new()
    {
        IntervalSeconds = heartbeat.IntervalSeconds, TimeoutSeconds = heartbeat.TimeoutSeconds
    };

    public static MediaSettingsDto ToDto(this CoordinatorMediaSettings media) => new()
    {
        MaxFileSizeBytes = media.MaxFileSizeBytes, StorageQuotaBytes = media.StorageQuotaBytes,
        ImageMaxSide = media.ImageMaxSide, ImageQuality = media.ImageQuality,
        AllowOriginalImages = media.AllowOriginalImages, VideoMaxSide = media.VideoMaxSide,
        AllowOriginalVideos = media.AllowOriginalVideos
    };

    public static UploadSettingsDto ToDto(this CoordinatorUploadSettings uploads) => new()
    {
        MaxUnattachedPerUser = uploads.MaxUnattachedUploadsPerUser,
        UnattachedLifetimeHours = uploads.UnattachedLifetimeHours,
        TokenLifetimeMinutes = uploads.TokenLifetimeMinutes
    };

    public static ProxySettingsDto ToDto(this CoordinatorProxySettings proxy) => new(
        proxy.Host, proxy.Port, proxy.Username, !string.IsNullOrEmpty(proxy.Password), proxy.RemoteDns,
        proxy.LinkPreviews, proxy.PushFcm, proxy.PushRelay);

    public static ProxyChange ToChange(this UpdateProxySettingsDto proxy) => new()
    {
        Host = proxy.Host,
        Port = proxy.Port,
        Username = proxy.Username,
        NewPassword = proxy.NewPassword,
        RemovePassword = proxy.RemovePassword,
        RemoteDns = proxy.RemoteDns,
        LinkPreviews = proxy.LinkPreviews,
        PushFcm = proxy.PushFcm,
        PushRelay = proxy.PushRelay
    };

    public static RateLimitSettingsDto ToDto(this CoordinatorRateLimitSettings limits) => new()
    {
        Global = limits.Global.ToDto(),
        AuthenticationPerIp = limits.AuthenticationPerIp.ToDto(),
        SessionManagement = limits.SessionManagement.ToDto(),
        SessionLayout = limits.SessionLayout.ToDto(),
        SessionMedia = limits.SessionMedia.ToDto(),
        MicrophoneMute = limits.MicrophoneMute.ToDto(),
        InboundResume = limits.InboundResume.ToDto(),
        Moderation = limits.Moderation.ToDto(),
        ChatWrite = limits.ChatWrite.ToDto(),
        ChatRead = limits.ChatRead.ToDto(),
        PushRegistration = limits.PushRegistration.ToDto(),
        MediaToken = limits.MediaToken.ToDto(),
        Query = limits.Query.ToDto(),
        Heartbeat = limits.Heartbeat.ToDto(),
        MaxRejectionsPerWindow = limits.MaxRejectionsPerWindow,
        RejectionWindowSeconds = limits.RejectionWindowSeconds,
        MaxConnectionsPerIp = limits.MaxConnectionsPerIp
    };

    private static RequestRateDto ToDto(this RequestRateSetting rate) =>
        new() { Count = rate.Count, PeriodSeconds = rate.PeriodSeconds };

    public static SfuNodeDto ToDto(this SfuNodeSettingsModel node, SfuNodeStatus? status) =>
        new(node.Id, node.Name, node.Host, node.Port, node.IsSecured, node.IsEnabled, status?.ToDto());

    public static SfuNodeStatusDto ToDto(this SfuNodeStatus status) =>
        new(status.State,
            status.RoundTripTime is { } roundTrip ? Math.Round(roundTrip.TotalMilliseconds, 1) : null,
            status.LastPingAtUtc,
            status.StateChangedAtUtc,
            status.Error,
            status.Load?.SessionCount,
            status.Load?.WorkerCount);

    public static CoordinatorSettingsChange ToChange(this UpdateCoordinatorSettingsDto settings) => new()
    {
        Name = settings.Name,
        Ip = settings.Ip,
        Port = settings.Port,
        PublicHost = settings.PublicHost,
        NewPassword = settings.NewPassword,
        RemovePassword = settings.RemovePassword,
        MaxOnlineUsers = settings.MaxOnlineUsers,
        MaxUsers = settings.MaxUsers,
        MaxBots = settings.MaxBots,
        IsMotdEnabled = settings.Motd.IsEnabled,
        MotdText = settings.Motd.Text,
        AllowedIps = settings.AccessList.AllowedIps,
        HeartbeatIntervalSeconds = settings.Heartbeat.IntervalSeconds,
        HeartbeatTimeoutSeconds = settings.Heartbeat.TimeoutSeconds,
        MaxFileSizeBytes = settings.Media.MaxFileSizeBytes,
        StorageQuotaBytes = settings.Media.StorageQuotaBytes,
        ImageMaxSide = settings.Media.ImageMaxSide,
        ImageQuality = settings.Media.ImageQuality,
        AllowOriginalImages = settings.Media.AllowOriginalImages,
        VideoMaxSide = settings.Media.VideoMaxSide,
        AllowOriginalVideos = settings.Media.AllowOriginalVideos,
        MaxUnattachedUploadsPerUser = settings.Uploads.MaxUnattachedPerUser,
        UnattachedUploadLifetimeHours = settings.Uploads.UnattachedLifetimeHours,
        MediaTokenLifetimeMinutes = settings.Uploads.TokenLifetimeMinutes,
        RateLimits = settings.RateLimits.ToChange(),
        SfuNodeIds = settings.SfuNodeIds,
        AreLinkPreviewsEnabled = settings.AreLinkPreviewsEnabled,
        IsWebClientEnabled = settings.IsWebClientEnabled,
        Proxy = settings.Proxy?.ToChange()
    };

    public static RateLimitsChange ToChange(this RateLimitSettingsDto limits) => new()
    {
        Global = limits.Global.ToChange(),
        AuthenticationPerIp = limits.AuthenticationPerIp.ToChange(),
        SessionManagement = limits.SessionManagement.ToChange(),
        SessionLayout = limits.SessionLayout.ToChange(),
        SessionMedia = limits.SessionMedia.ToChange(),
        MicrophoneMute = limits.MicrophoneMute.ToChange(),
        InboundResume = limits.InboundResume.ToChange(),
        Moderation = limits.Moderation.ToChange(),
        ChatWrite = limits.ChatWrite.ToChange(),
        ChatRead = limits.ChatRead.ToChange(),
        PushRegistration = limits.PushRegistration.ToChange(),
        MediaToken = limits.MediaToken.ToChange(),
        Query = limits.Query.ToChange(),
        Heartbeat = limits.Heartbeat.ToChange(),
        MaxRejectionsPerWindow = limits.MaxRejectionsPerWindow,
        RejectionWindowSeconds = limits.RejectionWindowSeconds,
        MaxConnectionsPerIp = limits.MaxConnectionsPerIp
    };

    private static RequestRateChange ToChange(this RequestRateDto rate) => new(rate.Count, rate.PeriodSeconds);
}
