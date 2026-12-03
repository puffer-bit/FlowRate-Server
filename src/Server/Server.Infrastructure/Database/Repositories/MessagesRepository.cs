using Microsoft.EntityFrameworkCore;
using Server.Core.Models.Media;
using Server.Core.Models.TextChat.Messages;
using Server.Database.Entities.TextChat;
using Server.Database;
using Server.Infrastructure.Mappers;
using Server.Application.Abstractions.Persistence;
using Server.Application.Coordinator.Sessions.Chat;

namespace Server.Infrastructure.Database.Repositories;

public class MessagesRepository : IMessagesRepository
{
    private readonly IDbContextFactory<ServerDbContext> _contextFactory;

    public MessagesRepository(IDbContextFactory<ServerDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }
    
    public async Task<ChatMessageModel> AddAsync(ChatMessageModel message, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var messageEntity = message.ToEntity();
        messageEntity.Revision = await NextRevisionAsync(context, message.ChatId, cancellationToken);
        
        await context.ChatMessagesEntities.AddAsync(messageEntity, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        var uploadIds = message.Images.SelectMany(image => new[] { image.UploadId, image.PreviewUploadId })
            .Concat(message.Files.SelectMany(file =>
                file.PreviewUploadId is { } preview ? new[] { file.UploadId, preview } : [file.UploadId]))
            .ToList();
        if (uploadIds.Count > 0)
        {
            var attached = await context.MediaUploads
                .Where(x => uploadIds.Contains(x.Id) && x.State == MediaUploadState.Completed)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.State, MediaUploadState.Attached)
                    .SetProperty(x => x.MessageId, messageEntity.Id), cancellationToken);

            if (attached != uploadIds.Count)
                throw new MediaUploadUnavailableException();
        }

        await transaction.CommitAsync(cancellationToken);

        messageEntity.LinkPreview = message.LinkPreview?.ToEntity();
        return messageEntity.ToModel(message.ReplyContent);
    }

    public async Task<List<ChatMessageModel>> GetByTakeSkipAsync(int chatId,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var entities = await WithContent(context.ChatMessagesEntities)
            .Where(x => x.ChatId == chatId)
            .OrderByDescending(x => x.SentTime)
            .ThenByDescending(x => x.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);
        
        return (await ToModelsAsync(context, entities, cancellationToken))
            .OrderBy(x => x.SentTime)
            .ToList();
    }

    public async Task<List<ChatMessageModel>> GetBeforeAsync(int chatId,
        int? beforeMessageId,
        int take,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var query = WithContent(context.ChatMessagesEntities).Where(x => x.ChatId == chatId);
        if (beforeMessageId is { } before)
            query = query.Where(x => x.Id < before);

        var entities = await query
            .OrderByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

        entities.Reverse();
        return await ToModelsAsync(context, entities, cancellationToken);
    }

    public async Task<List<ChatMessageModel>> GetAfterAsync(int chatId, int afterMessageId, int take,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await WithContent(context.ChatMessagesEntities)
            .Where(x => x.ChatId == chatId && x.Id > afterMessageId)
            .OrderBy(x => x.Id).Take(take).ToListAsync(cancellationToken);
        return await ToModelsAsync(context, entities, cancellationToken);
    }

    public async Task<List<ChatMessageModel>> GetPinnedAsync(int chatId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var entities = await WithContent(context.ChatMessagesEntities)
            .Where(x => x.ChatId == chatId && x.PinnedAt != null)
            .OrderByDescending(x => x.PinnedAt).ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);
        return await ToModelsAsync(context, entities, cancellationToken);
    }

    public async Task<int> CountPinnedAsync(int chatId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ChatMessagesEntities
            .CountAsync(x => x.ChatId == chatId && x.PinnedAt != null, cancellationToken);
    }

    public async Task<ChatChanges> GetChangesAsync(int chatId,
        long afterRevision,
        int take,
        int resetThreshold,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var revision = await context.ChatSessionEntities
            .Where(x => x.Id == chatId)
            .Select(x => x.LastRevision)
            .SingleAsync(cancellationToken);
        if (afterRevision > revision)
            return new ChatChanges([], revision, false, true);

        // Bounded to the revision read above, so a message sent meanwhile waits for the next fetch
        var changed = context.ChatMessagesEntities
            .IgnoreQueryFilters()
            .Where(x => x.ChatId == chatId && x.Revision > afterRevision && x.Revision <= revision);
        if (await changed.OrderBy(x => x.Revision).Skip(resetThreshold).AnyAsync(cancellationToken))
            return new ChatChanges([], revision, false, true);

        var entities = await WithContent(changed)
            .OrderBy(x => x.Revision)
            .Take(take + 1)
            .ToListAsync(cancellationToken);
        var hasMore = entities.Count > take;
        if (hasMore)
            entities.RemoveAt(take);

        foreach (var entity in entities.Where(e => e.IsDeleted))
            ClearContent(entity);

        return new ChatChanges(await ToModelsAsync(context, entities, cancellationToken), revision, hasMore, false);
    }

    public async Task<long> GetRevisionAsync(int chatId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        return await context.ChatSessionEntities
            .Where(x => x.Id == chatId)
            .Select(x => x.LastRevision)
            .SingleAsync(cancellationToken);
    }
    
    public async Task<ChatMessageModel?> GetByIdAsync(
        int messageId, 
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var entity = await WithContent(context.ChatMessagesEntities)
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(x => x.Id == messageId, cancellationToken);

        if (entity is null)
            return null;
        
        if (entity.IsDeleted)
            ClearContent(entity);
        
        return (await ToModelsAsync(context, [entity], cancellationToken))[0];
    }

    public async Task<ChatMessageModel?> GetByClientMessageIdAsync(int chatId, int senderUserId, Guid clientMessageId,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var entity = await WithContent(context.ChatMessagesEntities)
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(x => x.ChatId == chatId && x.SenderUserId == senderUserId
                                      && x.ClientMessageId == clientMessageId, cancellationToken);

        if (entity is null)
            return null;

        if (entity.IsDeleted)
            ClearContent(entity);

        return (await ToModelsAsync(context, [entity], cancellationToken))[0];
    }

    public async Task<IReadOnlyList<ChatMessageModel>> GetLastMessagesAsync(
        int chatId, 
        int count, 
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var entities = await WithContent(context.ChatMessagesEntities)
            .Where(x => x.ChatId == chatId)
            .OrderByDescending(x => x.Id)
            .Take(count)
            .ToListAsync(cancellationToken);

        entities.Reverse();
        return await ToModelsAsync(context, entities, cancellationToken);
    }

    public async Task<long?> DeleteAsync(int messageId, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var entity = await context.ChatMessagesEntities
            .FirstOrDefaultAsync(x => x.Id == messageId, cancellationToken);

        if (entity is null)
            return null;

        entity.IsDeleted = true;
        entity.PinnedAt = null;
        entity.PinnedByUserId = null;
        entity.Revision = await NextRevisionAsync(context, entity.ChatId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return entity.Revision;
    }

    public Task PurgeAsync(string chatId, CancellationToken cancellationToken = default)
    {
        throw new NotImplementedException();
    }

    public async Task<long> UpdateAsync(ChatMessageModel message, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        var entity = await context.ChatMessagesEntities
            .Include(x => x.TextContent)
            .Include(x => x.Reactions)
            .SingleAsync(x => x.Id == message.Id && x.ChatId == message.ChatId, cancellationToken);
        var updated = message.ToEntity();
        context.Entry(entity).CurrentValues.SetValues(updated);
        entity.TextContent = updated.TextContent;

        // Keep existing owned rows tracked so new reactions are inserted and removed ones deleted.
        entity.Reactions.RemoveAll(existing => !updated.Reactions.Any(
            reaction => reaction.UserId == existing.UserId && reaction.Emoji == existing.Emoji));
        foreach (var reaction in updated.Reactions)
            if (!entity.Reactions.Any(existing => existing.UserId == reaction.UserId && existing.Emoji == reaction.Emoji))
                entity.Reactions.Add(reaction);

        entity.Revision = await NextRevisionAsync(context, message.ChatId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return entity.Revision;
    }

    // Split: in one statement the images, videos, files and reactions of a message multiply each other's rows
    private static IQueryable<ChatMessageEntity> WithContent(IQueryable<ChatMessageEntity> messages) =>
        messages
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.TextContent)
            .Include(x => x.Images)
            .Include(x => x.Videos)
            .Include(x => x.Files)
            .Include(x => x.Reactions)
            .Include(x => x.LinkPreview);

    private static void ClearContent(ChatMessageEntity entity)
    {
        entity.TextContent = null;
        entity.Images?.Clear();
        entity.Videos?.Clear();
        entity.Files?.Clear();
        entity.Reactions?.Clear();
    }

    private static async Task<long> NextRevisionAsync(ServerDbContext context, int chatId,
        CancellationToken cancellationToken)
    {
        // Not composed further: EF would wrap the statement into a subquery, which an UPDATE cannot be
        var revisions = await context.Database
            .SqlQuery<long>($"""
                UPDATE "ChatSessions" SET "LastRevision" = "LastRevision" + 1
                WHERE "Id" = {chatId}
                RETURNING "LastRevision" AS "Value"
                """)
            .ToListAsync(cancellationToken);

        return revisions.Single();
    }

    private static async Task<List<ChatMessageModel>> ToModelsAsync(ServerDbContext context,
        List<ChatMessageEntity> entities, CancellationToken cancellationToken)
    {
        var targetIds = entities
            .Where(e => e.ReplyToMessageId.HasValue)
            .Select(e => e.ReplyToMessageId!.Value)
            .Distinct()
            .ToList();

        var targets = targetIds.Count == 0
            ? new Dictionary<int, ChatMessageEntity>()
            : await context.ChatMessagesEntities
                .AsNoTracking()
                .IgnoreQueryFilters()
                .AsSplitQuery()
                .Include(x => x.Images)
                .Include(x => x.Videos)
                .Include(x => x.Files)
                .Where(x => targetIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, cancellationToken);

        return entities
            .Select(e => e.ToModel(e.ReplyToMessageId is { } targetId
                ? targets.GetValueOrDefault(targetId).ToReplyContentModel(targetId)
                : null))
            .ToList();
    }
}
