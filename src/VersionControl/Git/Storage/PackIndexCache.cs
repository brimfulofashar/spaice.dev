namespace VersionControl.Git;

// Admit new indexes to the scan queue. Promote an index only on reuse of
// an exact ID, never on a directory scan. Otherwise a working set slightly
// above capacity can evict every index just before the next pass needs it.
internal sealed class PackIndexCache(long capacity)
{
    private readonly Dictionary<string, LinkedListNode<(string Path, PackIndex Index)>> _entries = new();
    private readonly LinkedList<(string Path, PackIndex Index)> _reused = new();
    private readonly LinkedList<(string Path, PackIndex Index)> _scanned = new();
    private readonly Lock _gate = new();
    private long _used, _protected;
    private Dictionary<ObjectId, string>? _locations;

    internal bool IsEmpty => Volatile.Read(ref _used) == 0;

    internal PackIndex? Find(ReadOnlySpan<char> path)
    {
        lock (_gate)
            return _entries.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(path, out var node) ?
                node.Value.Index : null;
    }

    internal PackIndex? Find(string path)
    {
        lock (_gate)
            return _entries.TryGetValue(path, out var node) ? node.Value.Index : null;
    }

    // A hit supplies the offset in the exact index that matched. The
    // caller must still check the index and reopen the pack. An eviction
    // hint supplies just the path.
    internal (string? Path, PackIndex? Index, long Offset) Candidate(ObjectId id, CancellationToken token)
    {
        long offset = -1;
        lock (_gate)
        {
            var node = Match(_reused) ?? Match(_scanned);
            if (node == null)
            {
                if (_locations != null && _locations.TryGetValue(id, out string? path) && !_entries.ContainsKey(path))
                    return (path, null, -1);
                return (null, null, -1);
            }
            if (node == _reused.First) return (node.Value.Path, node.Value.Index, offset);
            if (node.List == _scanned) _protected += node.Value.Index.Size;
            node.List!.Remove(node);
            _reused.AddFirst(node);
            // Leave room for new packs to become frequent. Demotion does
            // not evict an index while the whole working set fits.
            while (_protected > capacity - capacity / 16)
            {
                var old = _reused.Last!;
                _protected -= old.Value.Index.Size;
                _reused.RemoveLast();
                _scanned.AddFirst(old);
            }
            return (node.Value.Path, node.Value.Index, offset);
        }

        LinkedListNode<(string Path, PackIndex Index)>? Match(LinkedList<(string Path, PackIndex Index)> entries)
        {
            for (var node = entries.First; node != null; node = node.Next)
            {
                token.ThrowIfCancellationRequested();
                offset = node.Value.Index.FindOffset(id);
                if (offset >= 0) return node;
            }
            return null;
        }
    }

    internal void Remember(string path, PackIndex index)
    {
        lock (_gate)
        {
            Remove(path);
            if (index.Size > capacity) return;
            while (_used + index.Size > capacity)
            {
                _locations ??= new();
                Remove((_scanned.Last ?? _reused.Last!).Value.Path);
            }
            _entries.Add(path, _scanned.AddFirst((path, index)));
            _used += index.Size;
        }
    }

    // After the first eviction, remember a few successful directory searches.
    // A repeat can reload just that index instead of every evicted index
    // earlier in the directory. Never remember negative results.
    internal void RememberLocation(ObjectId id, string path)
    {
        lock (_gate)
        {
            if (_locations == null) return;
            if (_locations.Count == 64) _locations.Clear();
            _locations[id] = path;
        }
    }

    internal void Forget(string path)
    {
        lock (_gate)
        {
            Remove(path);
            if (_locations == null) return;
            foreach (var pair in _locations)
                if (pair.Value == path) _locations.Remove(pair.Key);
        }
    }

    private void Remove(string path)
    {
        if (!_entries.Remove(path, out var node)) return;
        if (node.List == _reused) _protected -= node.Value.Index.Size;
        node.List!.Remove(node);
        _used -= node.Value.Index.Size;
    }
}
