using System.Collections.Concurrent;
using Banking.UserProfiles.Contracts;

namespace Banking.UserProfiles.Client;

public sealed record ReceivedEvent(DateTimeOffset ReceivedAt, ProfileEvent Event);

/// <summary>Ring buffer of recent change events plus connection state; surfaced by the demo consumers.</summary>
public sealed class ProfileEventLog
{
    private readonly ConcurrentQueue<ReceivedEvent> _recent = new();
    public volatile bool Connected;
    public long Received;

    public void Add(ProfileEvent e)
    {
        Interlocked.Increment(ref Received);
        _recent.Enqueue(new ReceivedEvent(DateTimeOffset.UtcNow, e));
        while (_recent.Count > 100) _recent.TryDequeue(out _);
    }

    public IReadOnlyList<ReceivedEvent> Recent() => _recent.Reverse().ToArray();
}
