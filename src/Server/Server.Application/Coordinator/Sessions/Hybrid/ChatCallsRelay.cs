using Server.Application.Coordinator.Events;

namespace Server.Application.Coordinator.Sessions.Hybrid;

/// <summary>Hands changes of chats to their calls.</summary>
public sealed class ChatCallsRelay(IHybridSessionManager calls) : IEventHandler<ChatSessionReconfiguredEvent>, IEventHandler<ChatSessionDeletedEvent>
{
    public Task HandleAsync(ChatSessionReconfiguredEvent evt, CancellationToken ct = default) => Follow(evt.Session.Id);

    public Task HandleAsync(ChatSessionDeletedEvent evt, CancellationToken ct = default) => Follow(evt.SessionId);

    // The chat publishes these under its write lock, which ending a call takes to record it: run apart
    private Task Follow(int chatId)
    {
        _ = Task.Run(() => calls.OnChatChangedAsync(chatId));
        return Task.CompletedTask;
    }
}
