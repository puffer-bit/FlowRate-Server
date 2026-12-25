using Microsoft.Extensions.Logging;
using Server.Application.Abstractions.Persistence;
using Server.Core.Models.TextChat.Messages;
using Shared.Enums;

namespace Server.Application.Coordinator.Sessions.Chat;

/// <summary>What the operations on chats share.</summary>
internal static class ChatOperations
{
    /// <summary>Runs an operation; one that throws is logged and answered with <see cref="ErrorCode.Internal"/>.</summary>
    /// <param name="action">What it does, to follow "Error while" in the log.</param>
    public static async Task<ErrorCode?> GuardAsync(this ILogger logger, string action, Func<Task<ErrorCode?>> operation)
    {
        try
        {
            return await operation();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Error while {Action}.", action);
            return ErrorCode.Internal;
        }
    }

    /// <inheritdoc cref="GuardAsync(ILogger, string, Func{Task{ErrorCode?}})"/>
    public static async Task<(ErrorCode? result, T? value)> GuardAsync<T>(this ILogger logger, string action,
        Func<Task<(ErrorCode? result, T? value)>> operation) where T : class
    {
        try
        {
            return await operation();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Error while {Action}.", action);
            return (ErrorCode.Internal, null);
        }
    }

    /// <returns>Null also when the message belongs to another chat.</returns>
    public static async Task<ChatMessageModel?> GetOfChatAsync(this IMessagesRepository messages, int chatId,
        int messageId)
    {
        var message = await messages.GetByIdAsync(messageId);
        return message?.ChatId == chatId ? message : null;
    }
}
