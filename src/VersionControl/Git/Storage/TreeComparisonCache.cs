namespace VersionControl.Git;

// An overlapping report reuses most of its comparisons. Evict by last use
// so intervening reports displace old comparisons before the active ones.
internal sealed class TreeComparisonCache
{
    private const int Budget = 1 << 20;
    private readonly record struct Entry((ObjectId Before, ObjectId After) Key, GitChange[] Changes, int Cost);

    private readonly Dictionary<(ObjectId Before, ObjectId After), LinkedListNode<Entry>> _entries = [];
    private readonly LinkedList<Entry> _recent = [];
    private readonly Lock _gate = new();
    private int _remaining = Budget;

    internal GitChange[]? Find((ObjectId Before, ObjectId After) key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node)) return null;
            _recent.Remove(node);
            _recent.AddLast(node);
            return node.Value.Changes;
        }
    }

    internal void Remember((ObjectId Before, ObjectId After) key, GitChange[] changes, int cost)
    {
        cost = Math.Max(512, cost);
        if (cost > Budget) return;
        lock (_gate)
        {
            if (_entries.ContainsKey(key)) return;
            while (_remaining < cost)
            {
                var oldest = _recent.First!.Value;
                _recent.RemoveFirst();
                _entries.Remove(oldest.Key);
                _remaining += oldest.Cost;
            }
            _entries.Add(key, _recent.AddLast(new Entry(key, changes, cost)));
            _remaining -= cost;
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _recent.Clear();
            _remaining = Budget;
        }
    }
}
