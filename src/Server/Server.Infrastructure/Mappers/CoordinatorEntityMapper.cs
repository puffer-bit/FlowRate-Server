using Server.Core.Models.Coordinator;
using Server.Core.Models.Coordinator.Settings;
using Server.Database.Entities;

namespace Server.Infrastructure.Mappers;

public static class CoordinatorEntityMapper
{
    public static CoordinatorInstanceModel ToModel(this CoordinatorInstanceEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);

        return new CoordinatorInstanceModel(
            entity.Id, entity.Name, entity.IsDefault, entity.Ip, entity.Port,
            entity.CreateTime, entity.FirstLaunchTime, entity.CurrentLaunchTime,
            entity.MaxOnlineUsers, entity.MaxUsers,
            new MotdSettings(entity.IsMOTDEnabled, entity.MotdText),
            new AccessListSettings(entity.AllowedIPs),
            new CoordinatorHeartbeatSettings(entity.HeartbeatIntervalSeconds, entity.HeartbeatTimeoutSeconds),
            new CoordinatorMediaSettings(entity.MediaMaxFileSizeBytes, entity.MediaStorageQuotaBytes,
                entity.MediaImageMaxSide, entity.MediaImageQuality, entity.MediaAllowOriginalImages,
                entity.MediaVideoMaxSide, entity.MediaAllowOriginalVideos),
            new CoordinatorUploadSettings(entity.MaxUnattachedUploadsPerUser, entity.UnattachedUploadLifetimeHours,
                entity.MediaTokenLifetimeMinutes),
            entity.RateLimits,
            entity.SfuNodes.Select(node => node.Id), entity.PasswordHash, entity.Revision,
            entity.MaxBots, entity.AreLinkPreviewsEnabled,
            new CoordinatorProxySettings(entity.ProxyHost, entity.ProxyPort, entity.ProxyUsername, entity.ProxyPassword,
                entity.ProxyRemoteDns, entity.ProxyLinkPreviews, entity.ProxyPushFcm, entity.ProxyPushRelay),
            entity.PublicHost, entity.IsWebClientEnabled);
    }

    /// <summary>Maps scalar values only; the SFU node links are handled by the repository.</summary>
    public static CoordinatorInstanceEntity ToEntity(this CoordinatorInstanceModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        return new CoordinatorInstanceEntity
        {
            Id = model.Id,
            Name = model.Name,
            IsDefault = model.IsDefault,
            Ip = model.Ip,
            Port = model.Port,
            PublicHost = model.PublicHost,
            PasswordHash = model.PasswordHash,
            CreateTime = model.CreateTime,
            FirstLaunchTime = model.FirstLaunchTime,
            CurrentLaunchTime = model.CurrentLaunchTime,
            MaxOnlineUsers = model.MaxOnlineUsers,
            MaxUsers = model.MaxUsers,
            MaxBots = model.MaxBots,
            Revision = model.Revision,

            IsMOTDEnabled = model.Motd.IsEnabled,
            MotdText = model.Motd.Text,
            AllowedIPs = model.AccessList.AllowedIps.ToList(),

            HeartbeatIntervalSeconds = model.Heartbeat.IntervalSeconds,
            HeartbeatTimeoutSeconds = model.Heartbeat.TimeoutSeconds,

            MediaMaxFileSizeBytes = model.Media.MaxFileSizeBytes,
            MediaStorageQuotaBytes = model.Media.StorageQuotaBytes,
            MediaImageMaxSide = model.Media.ImageMaxSide,
            MediaImageQuality = model.Media.ImageQuality,
            MediaAllowOriginalImages = model.Media.AllowOriginalImages,
            MediaVideoMaxSide = model.Media.VideoMaxSide,
            MediaAllowOriginalVideos = model.Media.AllowOriginalVideos,

            MaxUnattachedUploadsPerUser = model.Uploads.MaxUnattachedUploadsPerUser,
            UnattachedUploadLifetimeHours = model.Uploads.UnattachedLifetimeHours,
            MediaTokenLifetimeMinutes = model.Uploads.TokenLifetimeMinutes,

            AreLinkPreviewsEnabled = model.AreLinkPreviewsEnabled,
            IsWebClientEnabled = model.IsWebClientEnabled,
            ProxyHost = model.Proxy.Host,
            ProxyPort = model.Proxy.Port,
            ProxyUsername = model.Proxy.Username,
            ProxyPassword = model.Proxy.Password,
            ProxyRemoteDns = model.Proxy.RemoteDns,
            ProxyLinkPreviews = model.Proxy.LinkPreviews,
            ProxyPushFcm = model.Proxy.PushFcm,
            ProxyPushRelay = model.Proxy.PushRelay,

            RateLimits = model.RateLimits
        };
    }

    public static List<CoordinatorInstanceModel> ToModelList(this IEnumerable<CoordinatorInstanceEntity> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return entities.Select(entity => entity.ToModel()).ToList();
    }
}
