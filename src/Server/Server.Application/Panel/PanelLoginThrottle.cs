using System.Collections.Concurrent;

namespace Server.Application.Panel;

/// <summary>
/// Slows down guessing: after <see cref="MaxFailures"/> failed attempts within <see cref="Window"/>, an address or a
/// username is refused for <see cref="LockTime"/>.
/// </summary>
public sealed class PanelLoginThrottle(TimeProvider time)
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);

    private sealed record Entry(int Failures, DateTimeOffset WindowStart, DateTimeOffset? LockedUntil);

    private readonly ConcurrentDictionary<string, Entry> _entries = new();

    /// <summary>How long the first locked key stays locked; null when none is.</summary>
    public TimeSpan? RetryAfter(params string[] keys)
    {
        var now = time.GetUtcNow();
        TimeSpan? longest = null;
        foreach (var key in keys)
            if (_entries.TryGetValue(key, out var entry) && entry.LockedUntil > now)
            {
                var left = entry.LockedUntil.Value - now;
                if (longest == null || left > longest) longest = left;
            }
        return longest;
    }

    public void Fail(params string[] keys)
    {
        var now = time.GetUtcNow();
        foreach (var key in keys)
            _entries.AddOrUpdate(key, _ => new Entry(1, now, null), (_, entry) =>
            {
                if (now - entry.WindowStart > Window)
                    entry = new Entry(0, now, null);
                var failures = entry.Failures + 1;
                return entry with { Failures = failures, LockedUntil = failures >= MaxFailures ? now + LockTime : null };
            });

        if (_entries.Count > 10_000)
            foreach (var (key, entry) in _entries)
                if (now - entry.WindowStart > Window && !(entry.LockedUntil > now))
                    _entries.TryRemove(key, out _);
    }

    public void Reset(params string[] keys)
    {
        foreach (var key in keys)
            _entries.TryRemove(key, out _);
    }
}
