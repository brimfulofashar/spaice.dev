using System.Buffers.Binary;
using System.Collections;
using System.Security.Cryptography;

namespace VersionControl.Git;

// A query owns a bitmap for each graph layer. Parent positions span
// the chain in oldest-first order. Edges can only stay put or go back.
internal sealed class CommitGraph
{
    private readonly CommitGraph? _previous;
    private readonly ReadOnlyMemory<byte> _names, _commits, _edges;
    private readonly int _width, _start;
    private readonly BitArray _reachable;
    private readonly Stack<int> _pending = new();

    private CommitGraph(CommitGraph? previous, int width, ReadOnlyMemory<byte> names,
        ReadOnlyMemory<byte> commits, ReadOnlyMemory<byte> edges)
    {
        _previous = previous;
        _start = previous == null ? 0 : previous._start + previous._reachable.Length;
        _names = names;
        _commits = commits;
        _edges = edges;
        _width = width;
        _reachable = new BitArray(names.Length / width);
    }

    internal bool Contains(ObjectId id)
    {
        var layer = Locate(id, out int position);
        return layer != null && layer._reachable[position];
    }

    internal bool Include(ObjectId id)
    {
        var layer = Locate(id, out int position);
        return layer != null && layer.Push(layer._start + position);
    }

    private CommitGraph? Locate(ObjectId id, out int position)
    {
        position = -1;
        for (var layer = this; layer != null; layer = layer._previous)
            if ((position = layer.Find(id)) >= 0) return layer;
        return null;
    }

    private int Find(ObjectId id)
    {
        int low = 0, high = _reachable.Length;
        while (low < high)
        {
            int mid = (low + high) / 2;
            var candidate = new ObjectId(_names.Span.Slice(mid * _width, _width));
            int order = candidate.CompareDigest(id);
            if (order < 0) low = mid + 1;
            else if (order > 0) high = mid;
            else return candidate == id ? mid : -1;
        }
        return -1;
    }

    internal static CommitGraph? Ancestors(string directory, ObjectId tip, CancellationToken token)
    {
        var graph = Load(directory, tip.Format, token);
        return graph != null && graph.Include(tip) && graph.Walk(token) ? graph : null;
    }

    internal static CommitGraph? Load(string directory, GitObjectFormat format, CancellationToken token)
    {
        string info = Path.Combine(directory, "objects", "info");
        int remaining = 64 << 20;
        try
        {
            string path = Path.Combine(info, "commit-graph");
            if (File.Exists(path))
                return Read(path, ref remaining, format, null, [], default, token);

            string folder = Path.Combine(info, "commit-graphs");
            path = Path.Combine(folder, "commit-graph-chain");
            if (!File.Exists(path) || new DirectoryInfo(folder).LinkTarget != null ||
                new FileInfo(path).LinkTarget != null) return null;
            int width = format.ByteLength();
            int line = width * 2 + 1;
            var chain = MetadataFile.ReadSnapshot(path, 256 * line, null, token);
            if (chain == null || chain.Length % line != 0) return null;
            var hashes = new byte[chain.Length / line * width];
            CommitGraph? graph = null;
            for (int i = 0; i < chain.Length / line; i++)
            {
                token.ThrowIfCancellationRequested();
                var text = System.Text.Encoding.ASCII.GetString(chain, i * line, line - 1);
                if (chain[(i + 1) * line - 1] != '\n' || !ObjectId.TryParse(text, out var hash)) return null;
                hash.CopyTo(hashes.AsSpan(i * width, width));
                path = Path.Combine(folder, $"graph-{hash}.graph");
                graph = Read(path, ref remaining, format, graph, hashes.AsSpan(0, i * width), hash, token);
                if (graph == null) return null;
            }
            return graph;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    private static CommitGraph? Read(string path, ref int remaining, GitObjectFormat format, CommitGraph? previous,
        ReadOnlySpan<byte> bases, ObjectId? expected, CancellationToken token)
    {
        if (new FileInfo(path).LinkTarget != null) return null;
        var data = MetadataFile.ReadSnapshot(path, remaining, null, token);
        int width = format.ByteLength();
        if (data == null || data.Length < 20 + width || !data.AsSpan(0, 5).SequenceEqual("CGPH\x01"u8) ||
            data[5] != (width == 20 ? 1 : 2) || data[7] != bases.Length / width ||
            expected is { } hash && new ObjectId(data.AsSpan(^width)) != hash) return null;
        var body = data.AsSpan(..^width);
        int chunks = data[6];
        int start = 8 + 12 * (chunks + 1);
        if (body.Length < start || !CryptographicOperations.HashData(format.HashAlgorithm(), body)
            .AsSpan().SequenceEqual(data.AsSpan(^width))) return null;

        ReadOnlyMemory<byte> names = default, commits = default, edges = default, chain = default;
        int count = -1;
        for (int i = 0; i < chunks; i++)
        {
            var row = body[(8 + i * 12)..];
            long end = BinaryPrimitives.ReadInt64BigEndian(row[16..]);
            if (BinaryPrimitives.ReadInt64BigEndian(row[4..]) != start || end < start || end > body.Length)
                return null;
            var chunk = data.AsMemory(start, (int)end - start);
            if (row[..4].SequenceEqual("OIDF"u8) && chunk.Length == 1024)
                count = BinaryPrimitives.ReadInt32BigEndian(chunk.Span[^4..]);
            else if (row[..4].SequenceEqual("OIDL"u8)) names = chunk;
            else if (row[..4].SequenceEqual("CDAT"u8)) commits = chunk;
            else if (row[..4].SequenceEqual("EDGE"u8)) edges = chunk;
            else if (row[..4].SequenceEqual("BASE"u8)) chain = chunk;
            start = (int)end;
        }
        if (!chain.Span.SequenceEqual(bases) || start != body.Length || BinaryPrimitives.ReadUInt32BigEndian(body[(8 + chunks * 12)..]) != 0 ||
            count <= 0 || names.Length != (long)count * width ||
            commits.Length != (long)count * (width + 16) || edges.Length % 4 != 0) return null;

        for (int i = 1; i < count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            if (names.Span.Slice((i - 1) * width, width).SequenceCompareTo(names.Span.Slice(i * width, width)) >= 0)
                return null;
        }

        remaining -= data.Length;
        return new CommitGraph(previous, width, names, commits, edges);
    }

    internal bool Walk(CancellationToken token)
    {
        for (var layer = this; layer != null; layer = layer._previous)
            if (!layer.WalkLayer(token)) return false;
        return true;
    }

    private bool WalkLayer(CancellationToken token)
    {
        const int noParent = 0x70000000;
        var commits = _commits.Span;
        var edges = _edges.Span;
        int remaining = edges.Length / 4;
        while (_pending.TryPop(out int position))
        {
            token.ThrowIfCancellationRequested();
            var parents = commits[(position * (_width + 16) + _width)..];
            int first = BinaryPrimitives.ReadInt32BigEndian(parents);
            int second = BinaryPrimitives.ReadInt32BigEndian(parents[4..]);
            if (first == noParent)
            {
                if (second != noParent) return false;
                continue;
            }
            if (!Push(first)) return false;
            if (second == noParent) continue;
            if (second >= 0)
            {
                if (!Push(second)) return false;
                continue;
            }

            // An octopus merge stores the remaining parents in EDGE. The
            // high bit on the final parent terminates this particular list.
            int index = second & int.MaxValue;
            int edge;
            do
            {
                token.ThrowIfCancellationRequested();
                if (index >= edges.Length / 4 || remaining-- == 0) return false;
                edge = BinaryPrimitives.ReadInt32BigEndian(edges[(index++ * 4)..]);
                if (!Push(edge & int.MaxValue)) return false;
            } while (edge >= 0);
        }
        return true;
    }

    private bool Push(int index)
    {
        var layer = this;
        while (index < layer._start && layer._previous != null) layer = layer._previous;
        index -= layer._start;
        if ((uint)index >= (uint)layer._reachable.Length) return false;
        if (!layer._reachable[index])
        {
            layer._reachable[index] = true;
            layer._pending.Push(index);
        }
        return true;
    }
}
