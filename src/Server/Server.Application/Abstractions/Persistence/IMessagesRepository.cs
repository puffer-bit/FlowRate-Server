using Server.Application.Coordinator.Sessions.Chat;
using Server.Core.Models.TextChat.Messages;

namespace Server.Application.Abstractions.Persistence;

public interface IMessagesRepository
{
    /// <returns>The message as it was stored: with its id, its revision and the ids of its attachments.</returns>
    Task<ChatMessageModel> AddAsync(ChatMessageModel message, CancellationToken cancellationToken = default);

    Task<List<ChatMessageModel>> GetByTakeSkipAsync(int chatId,
        int skip,
        int take,
        CancellationToken cancellationToken = default);

    Task<List<ChatMessageModel>> GetBeforeAsync(int chatId,
        int? beforeMessageId,
        int take,
        CancellationToken cancellationToken = default);

    Task<List<ChatMessageModel>> GetAfterAsync(int chatId, int afterMessageId, int take,
        CancellationToken cancellationToken = default);
    Task<List<ChatMessageModel>> GetPinnedAsync(int chatId, CancellationToken cancellationToken = default);
    Task<int> CountPinnedAsync(int chatId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Messages changed after <paramref name="afterRevision"/> up to the current revision of the chat, in revision order.
    /// Asks for a reset when the revision is one the chat never had or more than
    /// <paramref name="resetThreshold"/> messages changed since it.
    /// </summary>
    Task<ChatChanges> GetChangesAsync(int chatId,
        long afterRevision,
        int take,
        int resetThreshold,
        CancellationToken cancellationToken = default);

    Task<long> GetRevisionAsync(int chatId,
        CancellationToken cancellationToken = default);

    Task<ChatMessageModel?> GetByIdAsync(int messageId,
        CancellationToken cancellationToken = default);

    /// <summary>The message the author already sent to the chat with this client id, deleted ones too.</summary>
    Task<ChatMessageModel?> GetByClientMessageIdAsync(int chatId, int senderUserId, Guid clientMessageId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChatMessageModel>> GetLastMessagesAsync(int chatId,
        int count,
        CancellationToken cancellationToken = default);

    Task<long?> DeleteAsync(int messageId,
        CancellationToken cancellationToken = default);
    
    Task PurgeAsync(
        string chatId,
        CancellationToken cancellationToken = default);

    Task<long> UpdateAsync(
        ChatMessageModel message,
        CancellationToken cancellationToken = default);
}
