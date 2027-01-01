using Microsoft.EntityFrameworkCore;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.TextChat;
using Server.Database.Entities.TextChat;
using Server.Database;

namespace Server.Infrastructure.Database.Repositories;

public class ChatReadStateRepository : IChatReadStateRepository
{
    private readonly IDbContextFactory<ServerDbContext> _contextFactory;

    public ChatReadStateRepository(IDbContextFactory<ServerDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<IReadOnlyDictionary<int, int>> GetPositionsAsync(int userId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatReadStates
            .AsNoTracking()
            .Where(x => x.UserId == userId)
            .ToDictionaryAsync(x => x.ChatId, x => x.LastReadMessageId, cancellationToken);
    }

    public async Task<ChatReadMove> MoveAsync(int userId, int chatId, int messageId, DateTimeOffset? markAt,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var entity = await context.ChatReadStates
            .FirstOrDefaultAsync(x => x.UserId == userId && x.ChatId == chatId, cancellationToken);

        var moved = false;
        if (entity == null)
        {
            entity = new ChatReadStateEntity { UserId = userId, ChatId = chatId, LastReadMessageId = messageId };
            context.ChatReadStates.Add(entity);
            moved = messageId > 0;
        }
        else if (messageId > entity.LastReadMessageId)
        {
            entity.LastReadMessageId = messageId;
            moved = true;
        }

        if (moved && markAt is { } at)
        {
            context.ChatReadMarks.Add(new ChatReadMarkEntity
            {
                ChatId = chatId, UserId = userId, UpToMessageId = messageId,
                ReadAt = at
            });
        }

        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ChatReadMove(entity.LastReadMessageId, moved);
    }

    public async Task<IReadOnlyList<ChatUnreadMessage>> GetUnreadAsync(int chatId, int userId, int afterMessageId,
        int take, IReadOnlyCollection<int> exceptSenderIds, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatMessagesEntities
            .AsNoTracking()
            .Where(x => x.ChatId == chatId && x.Id > afterMessageId && !x.IsSystem && x.SenderUserId != userId
                        && !exceptSenderIds.Contains(x.SenderUserId)
                        && (x.ForwardedFromUserId == null || !exceptSenderIds.Contains(x.ForwardedFromUserId.Value)))
            .OrderBy(x => x.Id)
            .Take(take)
            .Select(x => new ChatUnreadMessage(x.Id, x.TextContent != null ? x.TextContent.Text : null,
                x.ForwardedFromUserId != null))
            .ToListAsync(cancellationToken);
    }

    public async Task<int> GetLastMessageIdAsync(int chatId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatMessagesEntities
            .AsNoTracking()
            .Where(x => x.ChatId == chatId)
            .MaxAsync(x => (int?)x.Id, cancellationToken) ?? 0;
    }

    public async Task<IReadOnlyDictionary<int, int>> GetLastMessageIdsAsync(IReadOnlyCollection<int> chatIds,
        CancellationToken cancellationToken = default)
    {
        if (chatIds.Count == 0)
            return new Dictionary<int, int>();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatMessagesEntities
            .AsNoTracking()
            .Where(x => chatIds.Contains(x.ChatId))
            .GroupBy(x => x.ChatId)
            .Select(g => new { ChatId = g.Key, Last = g.Max(x => x.Id) })
            .ToDictionaryAsync(x => x.ChatId, x => x.Last, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<int, int>> GetChatPositionsAsync(int chatId,
        IReadOnlyCollection<int> userIds, CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0)
            return new Dictionary<int, int>();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatReadStates
            .AsNoTracking()
            .Where(x => x.ChatId == chatId && userIds.Contains(x.UserId))
            .ToDictionaryAsync(x => x.UserId, x => x.LastReadMessageId, cancellationToken);
    }

    public Task StartChatAsync(int chatId, IReadOnlyCollection<int> userIds, int position,
        CancellationToken cancellationToken = default) =>
        StartAsync(userIds.Distinct().Select(userId => (userId, chatId, position)).ToList(), cancellationToken);

    public Task StartUserAsync(int userId, IReadOnlyDictionary<int, int> positions,
        CancellationToken cancellationToken = default) =>
        StartAsync(positions.Select(pair => (userId, pair.Key, pair.Value)).ToList(), cancellationToken);

    private async Task StartAsync(List<(int UserId, int ChatId, int Position)> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return;

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var userIds = rows.Select(row => row.UserId).Distinct().ToList();
        var chatIds = rows.Select(row => row.ChatId).Distinct().ToList();
        var existing = (await context.ChatReadStates
                .AsNoTracking()
                .Where(x => userIds.Contains(x.UserId) && chatIds.Contains(x.ChatId))
                .Select(x => new { x.UserId, x.ChatId })
                .ToListAsync(cancellationToken))
            .Select(x => (x.UserId, x.ChatId))
            .ToHashSet();

        foreach (var row in rows.Where(row => !existing.Contains((row.UserId, row.ChatId))))
            context.ChatReadStates.Add(new ChatReadStateEntity
                { UserId = row.UserId, ChatId = row.ChatId, LastReadMessageId = row.Position });

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another request gave one of them a position first: theirs stays, the others are tried one by one
            foreach (var entry in context.ChangeTracker.Entries<ChatReadStateEntity>().ToList())
                entry.State = EntityState.Detached;
            foreach (var row in rows.Where(row => !existing.Contains((row.UserId, row.ChatId))))
            {
                if (await context.ChatReadStates.AnyAsync(x => x.UserId == row.UserId && x.ChatId == row.ChatId,
                        cancellationToken))
                    continue;
                context.ChatReadStates.Add(new ChatReadStateEntity
                    { UserId = row.UserId, ChatId = row.ChatId, LastReadMessageId = row.Position });
                try
                {
                    await context.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException)
                {
                    foreach (var entry in context.ChangeTracker.Entries<ChatReadStateEntity>().ToList())
                        entry.State = EntityState.Detached;
                }
            }
        }
    }

    public async Task<IReadOnlyDictionary<int, int>> GetPeerPositionsAsync(int userId,
        IReadOnlyCollection<int> chatIds, CancellationToken cancellationToken = default)
    {
        if (chatIds.Count == 0)
            return new Dictionary<int, int>();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatReadStates
            .AsNoTracking()
            .Where(x => chatIds.Contains(x.ChatId) && x.UserId != userId)
            .GroupBy(x => x.ChatId)
            .Select(g => new { ChatId = g.Key, Position = g.Max(x => x.LastReadMessageId) })
            .ToDictionaryAsync(x => x.ChatId, x => x.Position, cancellationToken);
    }

    public async Task<IReadOnlyList<ChatMessageReader>> GetReadersAsync(int chatId, int messageId, int exceptUserId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var readers = await context.ChatReadStates
            .AsNoTracking()
            .Where(x => x.ChatId == chatId && x.UserId != exceptUserId && x.LastReadMessageId >= messageId)
            .Select(x => new
            {
                x.UserId,
                ReadAt = context.ChatReadMarks
                    .Where(m => m.ChatId == chatId && m.UserId == x.UserId && m.UpToMessageId >= messageId)
                    .Min(m => (DateTimeOffset?)m.ReadAt)
            })
            .ToListAsync(cancellationToken);

        return readers
            .Select(x => new ChatMessageReader(x.UserId,
                x.ReadAt is { } at ? at : null))
            .OrderBy(x => x.ReadAt ?? DateTimeOffset.MinValue)
            .ThenBy(x => x.UserId)
            .ToList();
    }

    public async Task<ChatReadTarget?> GetTargetAsync(int chatId, int messageId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatMessagesEntities
            .AsNoTracking()
            .Where(x => x.ChatId == chatId && x.Id == messageId)
            .Select(x => new ChatReadTarget(x.SenderUserId, x.IsSystem, x.IsDeleted))
            .FirstOrDefaultAsync(cancellationToken);
    }
}
