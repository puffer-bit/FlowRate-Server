using System.Runtime.InteropServices;
using Shared.Models.DataTransferObjects;
using Server.Application.Coordinator;

namespace Server.Application.Mappers;

public static class CoordinatorMapperExtensions
{
    private static readonly string ServerPlatform =
        $"{OsName()} {RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";

    public static CoordinatorSessionDTO ToDto(this ICoordinatorInstanceContext context, int connectedUsersCount)
    {
        var model = context.Model;

        return new CoordinatorSessionDTO
        {
            Id = model.Id,
            Name = model.Name,
            Address = model.Ip,
            Port = model.Port,
            ConnectedUsersCount = connectedUsersCount,
            ServerVersion = context.ServerVersion,
            ServerPlatform = ServerPlatform,
            CreatedAt = model.CreateTime,
            FirstLaunchedAt = model.FirstLaunchTime,
            LaunchedAt = model.CurrentLaunchTime,
            MaxOnlineUsers = model.MaxOnlineUsers,
            MaxUsers = model.MaxUsers,
            IsMOTDEnabled = model.Motd.IsEnabled,
            MOTDText = model.Motd.IsEnabled ? model.Motd.Text : null,
            IsPasswordProtected = !string.IsNullOrEmpty(model.PasswordHash),
            HeartbeatIntervalSeconds = model.Heartbeat.IntervalSeconds,
            HeartbeatTimeoutSeconds = model.Heartbeat.TimeoutSeconds,
            MaxFileSizeBytes = model.Media.MaxFileSizeBytes,
            StorageQuotaBytes = model.Media.StorageQuotaBytes,
            ImageMaxSide = model.Media.ImageMaxSide,
            ImageQuality = model.Media.ImageQuality,
            AllowOriginalImages = model.Media.AllowOriginalImages,
            VideoMaxSide = model.Media.VideoMaxSide,
            AllowOriginalVideos = model.Media.AllowOriginalVideos,
            SettingsRevision = model.Revision,
            Features = [..Shared.Protocol.ServerFeatures.All]
        };
    }

    private static string OsName() =>
        OperatingSystem.IsLinux() ? "Linux"
        : OperatingSystem.IsWindows() ? "Windows"
        : OperatingSystem.IsMacOS() ? "macOS"
        : RuntimeInformation.OSDescription;
}
