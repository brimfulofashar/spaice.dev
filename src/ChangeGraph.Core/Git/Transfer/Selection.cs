using Lokad.Git;

namespace ChangeGraph.Git.Transfer;

/// <summary>Works out which objects somebody lacks, from what they want and what they have.</summary>
internal static class Selection
{
    private sealed class Seen { public bool Theirs, Taken; }

    /// <param name="wants">Commits, tags or anything else that they are to have, with all that leads there.</param>
    /// <param name="has">Commits and tags they have, with all that leads there; what is not here is passed over.</param>
    /// <param name="end">Commits that history is to stop at: what came before them is not sent.</param>
    /// <param name="theirEnd">Commits that their history stops at now.</param>
    /// <param name="tags">Tags to send along when what they stand for is sent.</param>
    public static HashSet<ObjectId> Lacking(ObjectReader read, IEnumerable<ObjectId> wants, IEnumerable<ObjectId> has,
        IReadOnlySet<ObjectId>? end = null, IReadOnlySet<ObjectId>? theirEnd = null, IEnumerable<ObjectId>? tags = null)
    {
        var send = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);
        var seen = new Dictionary<ObjectId, Seen>(ObjectId.DigestComparer.Instance);
        var queue = new PriorityQueue<ObjectId, long>();
        var ours = 0; // how many in the queue are to be sent, as far as is known
        var others = new List<(ObjectId Id, GitObjectKind Kind)>();
        var hasTags = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);

        foreach (var id in has.Distinct())
        {
            if (!read.Has(id) || read.Peel(id) is not { } p) continue;
            hasTags.UnionWith(p.Tags);
            if (p.Kind == GitObjectKind.Commit) Meet(p.Id, theirs: true);
        }
        foreach (var id in wants.Distinct())
        {
            var p = read.Peel(id) ?? throw new InvalidDataException($"{id} is missing");
            send.UnionWith(p.Tags.Where(t => !hasTags.Contains(t)));
            if (p.Kind == GitObjectKind.Commit) Meet(p.Id, theirs: false);
            else others.Add((p.Id, p.Kind));
        }

        var commits = new List<ObjectId>();
        while (ours > 0 && queue.TryDequeue(out var id, out _))
        {
            var s = seen[id];
            s.Taken = true;
            if (!s.Theirs) { ours--; commits.Add(id); }
            if (s.Theirs ? theirEnd?.Contains(id) == true : end?.Contains(id) == true) continue;
            foreach (var p in read.Commit(id).Parents) Meet(p, s.Theirs);
        }

        // From the oldest on, only what a commit changed is looked at: the rest is with its parents.
        var done = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);
        commits.Reverse();
        foreach (var id in commits)
        {
            if (seen[id].Theirs) continue;
            send.Add(id);
            var c = read.Commit(id);
            Files(c.Tree, end?.Contains(id) == true ? [] : c.Parents.Select(p => read.Commit(p).Tree).ToArray());
        }
        foreach (var (id, kind) in others)
            if (kind == GitObjectKind.Tree) Files(id, []);
            else send.Add(id);
        foreach (var tag in tags ?? [])
            if (read.Peel(tag) is { } p && send.Contains(p.Id)) send.UnionWith(p.Tags);
        return send;

        void Meet(ObjectId id, bool theirs)
        {
            if (!seen.TryGetValue(id, out var s))
            {
                seen[id] = new Seen { Theirs = theirs };
                queue.Enqueue(id, -read.Commit(id).Time);
                if (!theirs) ours++;
                return;
            }
            if (!theirs || s.Theirs) return;
            // Met before as one to send: all that led to it is theirs too.
            var todo = new Stack<ObjectId>([id]);
            while (todo.TryPop(out var x))
            {
                if (!seen.TryGetValue(x, out var y) || y.Theirs) continue;
                y.Theirs = true;
                if (!y.Taken) { ours--; continue; } // its parents follow when its turn comes
                if (theirEnd?.Contains(x) != true) foreach (var p in read.Commit(x).Parents) todo.Push(p);
            }
        }

        void Files(ObjectId tree, ObjectId[] before)
        {
            if (before.Contains(tree) || !done.Add(tree)) return;
            send.Add(tree);
            var old = before.Distinct().Select(read.Tree).ToList();
            var same = old.SelectMany(t => t).Select(i => i.Id).ToHashSet(ObjectId.DigestComparer.Instance);
            foreach (var item in read.Tree(tree))
            {
                if (item.IsLink || same.Contains(item.Id)) continue;
                if (item.IsTree) Files(item.Id, old.SelectMany(t => t.Where(i => i.IsTree && i.Name == item.Name)).Select(i => i.Id).ToArray());
                else send.Add(item.Id);
            }
        }
    }

    /// <summary>
    /// The commits that a history of so many steps ends at: counted from some commits, the first being step one.
    /// Those with no parents are not among them.
    /// </summary>
    public static HashSet<ObjectId> Ends(ObjectReader read, IEnumerable<ObjectId> from, int depth)
    {
        var ends = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);
        var met = new HashSet<ObjectId>(from, ObjectId.DigestComparer.Instance);
        var now = met.ToList();
        for (var step = 1; now.Count > 0; step++)
        {
            var next = new List<ObjectId>();
            foreach (var id in now)
            {
                var parents = read.Commit(id).Parents;
                if (step < depth) next.AddRange(parents.Where(met.Add));
                else if (parents.Length > 0) ends.Add(id);
            }
            now = next;
        }
        return ends;
    }

    /// <summary>All commits from some on back to others, or to the start.</summary>
    public static HashSet<ObjectId> Back(ObjectReader read, IEnumerable<ObjectId> from, IReadOnlySet<ObjectId> end)
    {
        var met = new HashSet<ObjectId>(from, ObjectId.DigestComparer.Instance);
        var todo = new Stack<ObjectId>(met);
        while (todo.TryPop(out var id))
            if (!end.Contains(id)) foreach (var p in read.Commit(id).Parents) if (met.Add(p)) todo.Push(p);
        return met;
    }
}
