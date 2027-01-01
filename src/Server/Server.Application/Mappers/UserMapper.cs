using Server.Core.Models.User;
using Shared.Enums.User;
using Shared.Models.DataTransferObjects;

namespace Server.Application.Mappers;

public static class UserMapperExtensions
{
    /// <param name="viewerId">
    /// The user the DTO is for: they get <see cref="UserModel.OwnPresence"/>, which keeps invisible, everyone else
    /// what <see cref="UserModel.Presence"/> shows. Null when it goes to several users.
    /// </param>
    /// <param name="showIp">The address goes to the user themselves only, unless the viewer may see the user list.</param>
    public static UserDTO ToDto(this UserModel? entity, int? viewerId = null, bool showIp = false)
    {
        if (entity == null) return null!;
        return new UserDTO
        {
            Id = entity.Id,
            Username = entity.Username,
            Kind = entity.Kind,
            OwnerUserId = entity.OwnerUserId,
            Ip = showIp || entity.Id == viewerId ? entity.Ip : null,
            CoordinatorInstanceId = entity.CoordinatorInstanceId,
            RegionName = entity.RegionName,
            RegionCode = entity.RegionCode,
            DisplayName = entity.DisplayName,
            Prefix = entity.Prefix,
            AvatarUrl = entity.AvatarUrl,
            State = entity.State,
            FrozenUntil = entity.State == UserState.Suspended ? entity.FrozenUntil : null,
            Status = entity.Id == viewerId ? entity.OwnPresence : entity.Presence,
            // Like the status: an invisible user must not show where they are connected from
            Device = entity.Id == viewerId || entity.Presence != UserStatus.Offline ? entity.Device?.ToDto() : null,
            FirstConnectedAt = entity.FirstConnectionTime,
            LastConnectedAt = entity.LastConnectionTime,
            RoleIds = entity.RoleIds.Order().ToList()
        };
    }

    /// <param name="user">The user the relation is about.</param>
    public static UserRelationDTO ToDto(this UserRelation relation, UserModel? user) =>
        new(user.ToDto(relation.OwnerUserId), relation.IsContact, relation.IsBlocked);

    public static UserDeviceDTO ToDto(this UserDevice device) =>
        new(device.Platform, device.OsVersion, device.Architecture, device.AppVersion);
}
