using System.Collections.Concurrent;

namespace Server.Application.Coordinator.Sessions.Chat;

/// <summary>A lock that can be held across awaits; disposing what <see cref="EnterAsync"/> gives lets the next one in.</summary>
internal sealed class AsyncLock
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IDisposable> EnterAsync()
    {
        await _gate.WaitAsync();
        return new Entered(_gate);
    }

    private sealed class Entered(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}

/// <summary>Serializes the writes of one chat, so that its events come out in revision order.</summary>
internal sealed class ChatWriteLocks
{
    private readonly ConcurrentDictionary<int, AsyncLock> _locks = new();

    public Task<IDisposable> EnterAsync(int chatId) => _locks.GetOrAdd(chatId, _ => new AsyncLock()).EnterAsync();

    public void Forget(int chatId) => _locks.TryRemove(chatId, out _);
}
