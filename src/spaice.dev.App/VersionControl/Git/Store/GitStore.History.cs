using System.Collections;

namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>
    /// Returns all best common ancestors of two commits, including multiple bases for criss-cross merges.
    /// Returns an empty list for unrelated histories. Requires complete ancestry.
    /// </summary>
    public IReadOnlyList<ObjectId> MergeBases(ObjectId left, ObjectId right, CancellationToken cancellationToken = default)
    {
        if (left == right)
        {
            ReadCommit(right, cancellationToken);
            return [right];
        }
        var bases = new List<ObjectId>();
        using var cursor = new PackStore.Cursor(_packs);
        foreach (var node in Topological(right, left, cursor, cancellationToken))
            if (node.Reachable == Side.Both && !node.HasCommonChild)
                bases.Add(node.Id);
        return bases.AsReadOnly();
    }

    [Flags]
    private enum Side { Left = 1, Right = 2, Both = Left | Right }

    private sealed class HistoryNode(ObjectId id)
    {
        internal readonly ObjectId Id = id;
        internal IReadOnlyList<ObjectId> Parents = [];
        internal long Time;
        internal int Children;
        internal Side Reachable;
        internal bool HasCommonChild;
    }

    // Count children before walking so clock skew cannot put a parent ahead of
    // its descendants.
    private IEnumerable<HistoryNode> Topological(ObjectId right, ObjectId left,
        PackStore.Cursor cursor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var boundaries = _refs.ReadShallow(token);
        var nodes = new Dictionary<ObjectId, HistoryNode>(ObjectId.DigestComparer.Instance);
        var pending = new Queue<HistoryNode>();
        HistoryNode Discover(ObjectId id)
        {
            token.ThrowIfCancellationRequested();
            if (!nodes.TryGetValue(id, out var node))
            {
                node = new HistoryNode(id);
                nodes.Add(id, node);
                pending.Enqueue(node);
            }
            return node;
        }

        Discover(right).Reachable = Side.Right;
        Discover(left).Reachable |= Side.Left;
        while (pending.TryDequeue(out var node))
        {
            var commit = ReadCommit(node.Id, token, cursor);
            node.Time = commit.Committer.When.ToUnixTimeSeconds();
            // Missing edges can change the merge bases.
            if (boundaries.Contains(node.Id)) throw new ShallowHistoryException(node.Id);
            node.Parents = commit.Parents;
            foreach (var parent in node.Parents)
                Discover(parent).Children++;
        }

        var ready = new PriorityQueue<HistoryNode, (long Time, int Sequence)>();
        int sequence = 0;
        foreach (var node in nodes.Values)
        {
            token.ThrowIfCancellationRequested();
            if (node.Children == 0)
                ready.Enqueue(node, (-node.Time, sequence++));
        }
        while (ready.TryDequeue(out var node, out _))
        {
            token.ThrowIfCancellationRequested();
            yield return node;
            foreach (var id in node.Parents)
            {
                token.ThrowIfCancellationRequested();
                var parent = nodes[id];
                parent.Reachable |= node.Reachable;
                // A common ancestor is non-maximal exactly when it has a common child.
                parent.HasCommonChild |= node.Reachable == Side.Both;
                if (--parent.Children == 0)
                    ready.Enqueue(parent, (-parent.Time, sequence++));
            }
        }
        if (sequence != nodes.Count)
            throw new InvalidDataException("Cyclic commit ancestry.");
    }
}
