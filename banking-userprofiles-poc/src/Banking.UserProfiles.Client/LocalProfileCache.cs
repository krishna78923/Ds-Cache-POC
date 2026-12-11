using System.Collections.Concurrent;
using Banking.UserProfiles.Contracts;

namespace Banking.UserProfiles.Client;

/// <summary>Small in-process cache for one consuming application. Never the source of truth; always disposable.</summary>
public sealed class LocalProfileCache
{
    public sealed record Entry(UserProfileDto Profile, DateTimeOffset StoredAt);

    private readonly ConcurrentDictionary<long, Entry> _items = new();
    private readonly int _max;

    public LocalProfileCache(Microsoft.Extensions.Options.IOptions<UserProfileClientOptions> options) => _max = options.Value.LocalMaxEntries;

    public int Count => _items.Count;
    public IReadOnlyList<long> Ids => _items.Keys.OrderBy(k => k).ToArray();

    public bool TryGet(long id, out Entry entry) => _items.TryGetValue(id, out entry!);

    public void Set(UserProfileDto profile, DateTimeOffset now)
    {
        // Never replace a newer copy with an older one (events/responses can arrive out of order).
        _items.AddOrUpdate(profile.Id, new Entry(profile, now),
            (_, existing) => existing.Profile.Version > profile.Version ? existing : new Entry(profile, now));
        if (_items.Count > _max)
            foreach (var oldest in _items.OrderBy(kv => kv.Value.StoredAt).Take(_items.Count - _max))
                _items.TryRemove(oldest.Key, out _);
    }

    public void Touch(long id, DateTimeOffset now)
    {
        if (_items.TryGetValue(id, out var e)) _items[id] = e with { StoredAt = now };
    }

    public void Remove(long id) => _items.TryRemove(id, out _);

    public int RemoveWhereRole(string role)
    {
        var n = 0;
        foreach (var kv in _items)
            if (kv.Value.Profile.Roles.Contains(role, StringComparer.OrdinalIgnoreCase) && _items.TryRemove(kv.Key, out _)) n++;
        return n;
    }

    public void Clear() => _items.Clear();
}
