using System.Collections.Concurrent;

namespace VersionControl.Git;

// FIFO cache of immutable values, keyed only by verified IDs. Callers account
// for the retained payload and decoded data. Never hold the lock over I/O.
internal sealed class MetadataCache<TKey, T>(int budget, IEqualityComparer<TKey>? comparer = null) where TKey : struct where T : class
{
    // Readers need no lock. Only writers serialize insertion and eviction.
    private readonly ConcurrentDictionary<TKey, T> _entries = new(concurrencyLevel: 1, capacity: 7, comparer);
    private readonly Queue<(TKey Id, int Cost)> _insertionOrder = [];
    private readonly Lock _gate = new();
    private readonly int _capacity = budget;
    private readonly int _maxEntryCost = budget / 4;
    private int _remaining = budget;

    internal bool IsEmpty => _entries.IsEmpty;

    internal T? Find(TKey id) => _entries.TryGetValue(id, out var value) ? value : null;

    internal void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _insertionOrder.Clear();
            _remaining = _capacity;
        }
    }

    internal void Remember(TKey id, T value, int cost)
    {
        // Bound the entry count even for empty trees, and keep a single large
        // object from evicting the entire working set.
        cost = Math.Max(cost, 512);
        if (cost > _maxEntryCost) return;

        lock (_gate)
        {
            if (_remaining < cost && _entries.ContainsKey(id)) return;
            while (_remaining < cost)
            {
                var oldest = _insertionOrder.Dequeue();
                _entries.TryRemove(oldest.Id, out _);
                _remaining += oldest.Cost;
            }
            if (!_entries.TryAdd(id, value)) return;
            _insertionOrder.Enqueue((id, cost));
            _remaining -= cost;
        }
    }
}
