namespace Banking.UserProfiles.Grains;

/// <summary>
/// Thread-safe LRU bookkeeping. Orleans' activation collector is idle-based, NOT size-bounded, so the
/// hard cap on cached profiles per silo is enforced explicitly with this tracker.
/// </summary>
public sealed class LruTracker<TKey> where TKey : notnull
{
    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<TKey>> _map = new();
    private readonly LinkedList<TKey> _order = new(); // First = most recently used
    private readonly int _capacity;

    public LruTracker(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _capacity = capacity;
    }

    public int Count { get { lock (_gate) return _map.Count; } }

    /// <summary>Marks the key most-recently-used and returns keys that must be evicted to stay within capacity.</summary>
    public IReadOnlyList<TKey> Touch(TKey key)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node)) { _order.Remove(node); _order.AddFirst(node); }
            else _map[key] = _order.AddFirst(key);

            List<TKey>? victims = null;
            while (_map.Count > _capacity)
            {
                var last = _order.Last!;
                _order.RemoveLast();
                _map.Remove(last.Value);
                (victims ??= new List<TKey>()).Add(last.Value);
            }
            return victims ?? (IReadOnlyList<TKey>)Array.Empty<TKey>();
        }
    }

    public bool Remove(TKey key)
    {
        lock (_gate)
        {
            if (!_map.Remove(key, out var node)) return false;
            _order.Remove(node);
            return true;
        }
    }

    /// <summary>Most-recently-used first.</summary>
    public IReadOnlyList<TKey> Snapshot(int max)
    {
        lock (_gate) return _order.Take(Math.Max(0, max)).ToArray();
    }
}
