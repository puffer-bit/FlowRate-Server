using Server.Core.Models.User;

namespace Server.Application.Abstractions.Persistence;

public interface IUserRelationRepository
{
    /// <summary>The relations of every user of the coordinator.</summary>
    Task<IReadOnlyList<UserRelation>> GetByCoordinatorIdAsync(string coordinatorInstanceId);

    /// <summary>Saves the relation in place of the one there was; an empty one is removed.</summary>
    Task SaveAsync(UserRelation relation);
}
