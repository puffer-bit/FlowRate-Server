using Server.Core.Models.User;
using Server.Database.Entities;

namespace Server.Infrastructure.Mappers;

public static class UserEntityMapper
{
    public static UserModel ToModel(this UserEntity? entity)
    {
        if (entity == null) return null!;
        return new UserModel(entity.Id, entity.CoordinatorInstanceId, entity.Username, entity.State, entity.LastStatus,
            entity.FirstConnectionTime, entity.LastConnectionTime,
            entity.Ip, entity.RegionName, entity.RegionCode, entity.DisplayName, entity.Prefix, entity.AvatarUrl,
            entity.Roles.Select(role => role.RoleId), entity.Kind, entity.OwnerUserId, entity.FrozenUntil);
    }

    public static UserEntity ToEntity(this UserModel? model, byte[]? identityHash)
    {
        if (model == null) return null!;
        return new UserEntity
        {
            Id = model.Id,
            IdentityHash = identityHash,
            Username = model.Username,
            Kind = model.Kind,
            OwnerUserId = model.OwnerUserId,
            Ip = model.Ip ?? string.Empty,
            CoordinatorInstanceId = model.CoordinatorInstanceId,
            RegionName = model.RegionName,
            RegionCode = model.RegionCode,
            DisplayName = model.DisplayName,
            Prefix = model.Prefix,
            AvatarUrl = model.AvatarUrl,
            State = model.State,
            FrozenUntil = model.FrozenUntil,
            LastStatus = model.Status,
            FirstConnectionTime = model.FirstConnectionTime,
            LastConnectionTime = model.LastConnectionTime
        };
    }
    
    public static IDictionary<int, UserModel> ToModelDictionary(
        this IDictionary<int, UserEntity> source)
    {
        if (source == null)
            throw new ArgumentNullException(nameof(source));

        return source.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToModel()
        );
    }
    
    public static IDictionary<string, UserEntity> ToEntityDictionary(
        this IDictionary<string, (UserModel model, byte[] identityHash)> source)
    {
        if (source == null)
            throw new ArgumentNullException(nameof(source));

        return source.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.model.ToEntity(pair.Value.identityHash)
        );
    }
}