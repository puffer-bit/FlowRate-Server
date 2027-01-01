using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Media;
using Shared.Enums;

namespace Server.Application.Coordinator.Users;

/// <summary>
/// Deletes a user with what the database does not remove by itself: the file of the avatar and the devices that get
/// push notifications. The messages stay.
/// </summary>
public sealed class UserRemoval(ILogger logger, IUserManager users, IMediaService media, IPushDeviceRepository pushDevices,
    string coordinatorInstanceId)
{
    public async Task<ErrorCode?> RemoveAsync(int userId)
    {
        var avatarUrl = (await users.GetUserAsync(userId))?.AvatarUrl;
        if (await users.DeleteUser(userId) is { } error)
            return error;

        // The user is gone already, so a failure here is only logged
        try
        {
            await pushDevices.RemoveByUserAsync(coordinatorInstanceId, userId);
            if (AvatarAddress.UploadIdOf(avatarUrl) is { } avatarId)
                await media.RemoveAvatarAsync(avatarId);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Removing what the deleted user {UserId} left behind failed.", userId);
        }

        return null;
    }
}
