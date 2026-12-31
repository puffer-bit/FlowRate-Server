using Microsoft.EntityFrameworkCore;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.User;
using Server.Database;
using Server.Database.Entities;

namespace Server.Infrastructure.Database.Repositories;

public class UserRelationRepository(IDbContextFactory<ServerDbContext> contextFactory) : IUserRelationRepository
{
    public async Task<IReadOnlyList<UserRelation>> GetByCoordinatorIdAsync(string coordinatorInstanceId)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        return await (from relation in context.UserRelations.AsNoTracking()
            join owner in context.UserEntities on relation.OwnerUserId equals owner.Id
            where owner.CoordinatorInstanceId == coordinatorInstanceId
            select new UserRelation(relation.OwnerUserId, relation.TargetUserId, relation.IsContact, relation.IsBlocked))
            .ToListAsync();
    }

    public async Task SaveAsync(UserRelation relation)
    {
        await using var context = await contextFactory.CreateDbContextAsync();
        var entity = await context.UserRelations.FindAsync(relation.OwnerUserId, relation.TargetUserId);
        if (relation.IsEmpty)
        {
            if (entity == null)
                return;
            context.UserRelations.Remove(entity);
        }
        else
        {
            if (entity == null)
                context.UserRelations.Add(entity = new UserRelationEntity
                {
                    OwnerUserId = relation.OwnerUserId, TargetUserId = relation.TargetUserId
                });
            entity.IsContact = relation.IsContact;
            entity.IsBlocked = relation.IsBlocked;
        }
        await context.SaveChangesAsync();
    }
}
