using Orleans;
using System.Collections.Concurrent;
using System.Threading.Channels;
using Banking.UserProfiles.Contracts;

namespace Banking.UserProfiles.Api;

public sealed record RolesRequest(string[]? Roles, long? ExpectedVersion, string? Reason);
public sealed record PermissionsRequest(string[]? Permissions, long? ExpectedVersion, string? Reason);
public sealed record AccessRequest(string[]? Roles, string[]? Permissions, long? ExpectedVersion, string? Reason);
public sealed record RolePermissionsRequest(string[]? Permissions, string? Reason);

/// <summary>Fans events out to every connected SSE consumer. Bounded per-subscriber buffers: a slow consumer can't hurt the API.</summary>
public sealed class EventFanout
{
    private readonly ConcurrentDictionary<Guid, Channel<ProfileEvent>> _subs = new();

    public int Subscribers => _subs.Count;

    public Subscription Subscribe()
    {
        var id = Guid.NewGuid();
        var ch = Channel.CreateBounded<ProfileEvent>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true
        });
        _subs[id] = ch;
        return new Subscription(ch.Reader, () => _subs.TryRemove(id, out _));
    }

    public void Publish(ProfileEvent e)
    {
        foreach (var ch in _subs.Values) ch.Writer.TryWrite(e);
    }

    public sealed class Subscription(ChannelReader<ProfileEvent> reader, Action onDispose) : IDisposable
    {
        public ChannelReader<ProfileEvent> Reader { get; } = reader;
        public void Dispose() => onDispose();
    }
}

/// <summary>Registers this API instance as an Orleans observer of the relay grain and re-subscribes before expiry.</summary>
public sealed class ProfileEventBridge(IClusterClient client, EventFanout fanout, ILogger<ProfileEventBridge> log)
    : BackgroundService, IProfileEventObserver
{
    public void OnEvent(ProfileEvent e) => fanout.Publish(e);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var self = client.CreateObjectReference<IProfileEventObserver>(this);
        while (!stop.IsCancellationRequested)
        {
            try { await client.GetGrain<IProfileEventRelayGrain>(0).SubscribeAsync(self); }
            catch (Exception ex) { log.LogWarning(ex, "Could not (re)subscribe to the profile event relay"); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (OperationCanceledException) { break; }
        }
    }
}
