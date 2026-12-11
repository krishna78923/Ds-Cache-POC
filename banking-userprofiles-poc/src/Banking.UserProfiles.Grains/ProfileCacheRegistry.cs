using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.Options;
using Orleans.Runtime;

namespace Banking.UserProfiles.Grains;

public sealed class ProfileCacheOptions
{
    /// <summary>Hard cap of cached profiles per silo (LRU). Two silos => up to 2x this.</summary>
    public int MaxProfilesPerSilo { get; set; } = 1000;
    /// <summary>Absolute lifetime of a cached profile; after this it is always reloaded from the database.</summary>
    public TimeSpan AbsoluteTtl { get; set; } = TimeSpan.FromMinutes(5);
    /// <summary>Within this window a cached profile is trusted; afterwards a cheap version check runs first.</summary>
    public TimeSpan RevalidateAfter { get; set; } = TimeSpan.FromSeconds(30);
    /// <summary>Orleans activation collection (idle) age for profile grains.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(15);
}

/// <summary>Per-silo singleton: LRU membership + counters exposed through the silo admin endpoint.</summary>
public sealed class ProfileCacheRegistry
{
    private readonly LruTracker<long> _lru;
    private readonly int _capacity;
    private long _hits, _misses, _revalidations, _revalidationReloads, _ttl, _lruEvictions, _broadcasts, _broadcastEvictions;

    public string Node { get; }

    public ProfileCacheRegistry(IOptions<ProfileCacheOptions> options, ILocalSiloDetails silo)
    {
        _capacity = options.Value.MaxProfilesPerSilo;
        _lru = new LruTracker<long>(_capacity);
        Node = silo.Name;
    }

    public IReadOnlyList<long> Touch(long userId)
    {
        var victims = _lru.Touch(userId);
        if (victims.Count > 0) Interlocked.Add(ref _lruEvictions, victims.Count);
        return victims;
    }

    public void Remove(long userId) => _lru.Remove(userId);

    public void CountHit() => Interlocked.Increment(ref _hits);
    public void CountMiss() => Interlocked.Increment(ref _misses);
    public void CountRevalidation() => Interlocked.Increment(ref _revalidations);
    public void CountRevalidationReload() => Interlocked.Increment(ref _revalidationReloads);
    public void CountTtlExpiration() => Interlocked.Increment(ref _ttl);
    public void CountBroadcast() => Interlocked.Increment(ref _broadcasts);
    public void CountBroadcastEviction() => Interlocked.Increment(ref _broadcastEvictions);

    public CacheNodeStats Snapshot(int maxIds) => new(
        Node, _lru.Count, _capacity,
        Interlocked.Read(ref _hits), Interlocked.Read(ref _misses),
        Interlocked.Read(ref _revalidations), Interlocked.Read(ref _revalidationReloads),
        Interlocked.Read(ref _ttl), Interlocked.Read(ref _lruEvictions),
        Interlocked.Read(ref _broadcasts), Interlocked.Read(ref _broadcastEvictions),
        _lru.Snapshot(maxIds).ToArray());
}
