using System.Collections.Concurrent;

namespace Server.Application.Coordinator.Authentication;

/// <summary>
/// Slows down guessing the password or one-time code of one account from many connections and addresses: after
/// <see cref="MaxFailures"/> wrong proofs within <see cref="Window"/>, the account takes no proof for
/// <see cref="LockTime"/>. Logins with a device key, the recovery key or a login code do not go through it.
/// </summary>
public sealed class AccountProofThrottle(TimeProvider time)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);
    private const int MaxEntries = 10_000;

    private sealed record Entry(int Failures, DateTimeOffset WindowStart, DateTimeOffset? LockedUntil);

    private readonly ConcurrentDictionary<int, Entry> _entries = new();

    public AccountProofThrottle() : this(TimeProvider.System)
    {
    }

    public bool IsLocked(int userId) =>
        _entries.TryGetValue(userId, out var entry) && entry.LockedUntil > time.GetUtcNow();

    public void Fail(int userId)
    {
        var now = time.GetUtcNow();
        _entries.AddOrUpdate(userId, _ => new Entry(1, now, null), (_, entry) =>
        {
            if (entry.LockedUntil > now)
                return entry;
            if (now - entry.WindowStart > Window)
                entry = new Entry(0, now, null);
            var failures = entry.Failures + 1;
            return entry with { Failures = failures, LockedUntil = failures >= MaxFailures ? now + LockTime : null };
        });

        if (_entries.Count > MaxEntries)
            foreach (var (key, entry) in _entries)
                if (now - entry.WindowStart > Window && !(entry.LockedUntil > now))
                    _entries.TryRemove(key, out _);
    }

    public void Reset(int userId) => _entries.TryRemove(userId, out _);
}
