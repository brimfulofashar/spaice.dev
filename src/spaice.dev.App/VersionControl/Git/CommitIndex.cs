using System.Buffers.Binary;
using System.Security.Cryptography;
using VersionControl.Storage;

namespace VersionControl.Git;

/// <summary>
/// Git's commit-graph file (objects/info/commit-graph): for each commit its parents, its time and how long the way to
/// the beginning is. With it, history is walked without opening the commits. Git reads and writes the same file.
/// </summary>
internal sealed class CommitIndex
{
    private const uint None = 0x70000000, Edge = 0x80000000;
    private readonly byte[] _data;
    private readonly int _names, _commits, _edges;
    public int Count { get; }

    private CommitIndex(byte[] data, int count, int names, int commits, int edges)
    {
        (_data, Count, _names, _commits, _edges) = (data, count, names, commits, edges);
    }

    private static string PathIn(string dir) => Path.Combine(dir, "objects", "info", "commit-graph");

    public static CommitIndex? Load(string dir)
    {
        try
        {
            var path = PathIn(dir);
            if (!File.Exists(path)) return null;
            var d = Files.Read(path);
            if (d.Length < 1100 || !d.AsSpan(0, 6).SequenceEqual("CGPH\x01\x01"u8) || d[7] != 0) return null;
            if (!SHA1.HashData(d.AsSpan(0, d.Length - 20)).AsSpan().SequenceEqual(d.AsSpan(d.Length - 20))) return null;
            int fan = -1, names = -1, commits = -1, edges = -1;
            for (var i = 0; i < d[6]; i++)
            {
                var row = d.AsSpan(8 + i * 12);
                var at = (int)BinaryPrimitives.ReadInt64BigEndian(row[4..]);
                if (row[..4].SequenceEqual("OIDF"u8)) fan = at;
                else if (row[..4].SequenceEqual("OIDL"u8)) names = at;
                else if (row[..4].SequenceEqual("CDAT"u8)) commits = at;
                else if (row[..4].SequenceEqual("EDGE"u8)) edges = at;
            }
            if (fan < 0 || names < 0 || commits < 0) return null;
            return new CommitIndex(d, BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(fan + 1020)), names, commits, edges);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public int Find(string id)
    {
        Span<byte> name = stackalloc byte[20];
        Convert.FromHexString(id, name, out _, out _);
        int low = 0, high = Count;
        while (low < high)
        {
            var mid = (low + high) / 2;
            var order = _data.AsSpan(_names + mid * 20, 20).SequenceCompareTo(name);
            if (order == 0) return mid;
            if (order < 0) low = mid + 1; else high = mid;
        }
        return -1;
    }

    public string Name(int i) => Convert.ToHexStringLower(_data.AsSpan(_names + i * 20, 20));
    private uint Word(int i, int at) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(_commits + i * 36 + at));
    public uint Level(int i) => Word(i, 28) >> 2;
    public long Time(int i) => ((long)(Word(i, 28) & 3) << 32) | Word(i, 32);

    public List<int> Parents(int i)
    {
        var list = new List<int>(1);
        var (a, b) = (Word(i, 20), Word(i, 24));
        if (a != None) list.Add((int)a);
        if (b == None) return list;
        if ((b & Edge) == 0) { list.Add((int)b); return list; }
        for (var at = (int)(b & ~Edge); ; at++)
        {
            var e = BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(_edges + at * 4));
            list.Add((int)(e & ~Edge));
            if ((e & Edge) != 0) return list;
        }
    }

    /// <summary>Writes the file for all commits that a branch or tag leads to.</summary>
    public static void Write(GitRepo repo)
    {
        // A shallow clone lacks the beginning, and a chain of files is looked after by git.
        if (File.Exists(Path.Combine(repo.Dir, "shallow")) || Directory.Exists(Path.Combine(repo.Dir, "objects", "info", "commit-graphs"))) return;
        var all = new Dictionary<string, GitCommitInfo>(StringComparer.Ordinal);
        var todo = new Stack<string>(repo.Branches().Values.Concat(repo.RemoteBranches().Values).Concat(repo.TagList().Select(t => t.Commit)));
        while (todo.TryPop(out var id))
            if (!all.ContainsKey(id))
            {
                var c = all[id] = repo.Commit(id);
                foreach (var p in c.Parents) todo.Push(p);
            }
        if (all.Count == 0) return;
        var names = all.Keys.Order(StringComparer.Ordinal).ToList();
        var place = names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);

        var level = new uint[names.Count];
        var stack = new Stack<int>();
        for (var i = 0; i < names.Count; i++)
        {
            stack.Push(i);
            while (stack.TryPeek(out var at))
            {
                if (level[at] != 0) { stack.Pop(); continue; }
                var parents = all[names[at]].Parents.Select(p => place[p]).ToList();
                var open = parents.Where(p => level[p] == 0).ToList();
                if (open.Count == 0) { level[at] = 1 + (parents.Count == 0 ? 0 : parents.Max(p => level[p])); stack.Pop(); }
                else foreach (var p in open) stack.Push(p);
            }
        }

        using var oids = new MemoryStream();
        using var data = new MemoryStream();
        using var edges = new MemoryStream();
        var fan = new int[256];
        void Put(Stream to, uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); to.Write(b); }
        for (var i = 0; i < names.Count; i++)
        {
            var c = all[names[i]];
            var name = Convert.FromHexString(names[i]);
            oids.Write(name);
            fan[name[0]]++;
            data.Write(Convert.FromHexString(c.Tree));
            Put(data, c.Parents.Count > 0 ? (uint)place[c.Parents[0]] : None);
            if (c.Parents.Count <= 2) Put(data, c.Parents.Count == 2 ? (uint)place[c.Parents[1]] : None);
            else
            {
                Put(data, Edge | (uint)(edges.Length / 4));
                for (var p = 1; p < c.Parents.Count; p++) Put(edges, (uint)place[c.Parents[p]] | (p == c.Parents.Count - 1 ? Edge : 0));
            }
            var time = Math.Clamp(c.Committed, 0, 0x3FFFFFFFFL);
            Put(data, level[i] << 2 | (uint)(time >> 32));
            Put(data, (uint)time);
        }
        using var fans = new MemoryStream();
        for (int i = 0, sum = 0; i < 256; i++) Put(fans, (uint)(sum += fan[i]));

        var chunks = new List<(string Id, byte[] Data)> { ("OIDF", fans.ToArray()), ("OIDL", oids.ToArray()), ("CDAT", data.ToArray()) };
        if (edges.Length > 0) chunks.Add(("EDGE", edges.ToArray()));
        using var file = new MemoryStream();
        file.Write("CGPH\x01\x01"u8);
        file.WriteByte((byte)chunks.Count);
        file.WriteByte(0);
        long start = 8 + 12 * (chunks.Count + 1);
        Span<byte> offset = stackalloc byte[8];
        foreach (var (id, bytes) in chunks.Append(("\0\0\0\0", Array.Empty<byte>())))
        {
            file.Write(System.Text.Encoding.ASCII.GetBytes(id));
            BinaryPrimitives.WriteInt64BigEndian(offset, start);
            file.Write(offset);
            start += bytes.Length;
        }
        foreach (var (_, bytes) in chunks) file.Write(bytes);
        file.Write(SHA1.HashData(file.ToArray()));
        // Git keeps this file read-only.
        var path = PathIn(repo.Dir);
        if (File.Exists(path)) File.SetAttributes(path, FileAttributes.Normal);
        Files.Write(path, file.ToArray(), durable: false);
    }
}

/// <summary>Questions about history, answered from the commit index where it has the commits and by opening them where not.</summary>
internal sealed class CommitWalk(GitRepo repo)
{
    private readonly CommitIndex? _index = CommitIndex.Load(repo.Dir);
    private readonly Dictionary<string, (uint Level, long Time, string[] Parents)> _known = new(StringComparer.Ordinal);

    /// <summary>Commits that were opened because the index does not have them.</summary>
    public int Opened { get; private set; }

    private (uint Level, long Time, string[] Parents) Look(string id)
    {
        if (_known.TryGetValue(id, out var known)) return known;
        if (_index?.Find(id) is >= 0 and var at) return _known[id] = (_index.Level(at), _index.Time(at), _index.Parents(at).Select(_index.Name).ToArray());
        Opened++;
        var c = repo.Commit(id);
        return _known[id] = (uint.MaxValue, c.Committed, c.Parents.ToArray());
    }

    public bool IsAncestor(string older, string newer)
    {
        if (older == newer) return true;
        var floor = Look(older).Level;
        var seen = new HashSet<string>(StringComparer.Ordinal) { newer };
        var todo = new Stack<string>(seen);
        while (todo.TryPop(out var id))
            foreach (var p in Look(id).Parents)
            {
                if (p == older) return true;
                // One that is no further from the beginning cannot come after it.
                if (floor != uint.MaxValue && Look(p).Level <= floor) continue;
                if (seen.Add(p)) todo.Push(p);
            }
        return false;
    }

    /// <summary>The latest commit that both have, found by going back from both at once until all that is left is known to both.</summary>
    public string? Split(string a, string b)
    {
        if (a == b) return a;
        const int A = 1, B = 2, Old = 4;
        var flags = new Dictionary<string, int>(StringComparer.Ordinal) { [a] = A, [b] = B };
        var queue = new PriorityQueue<string, (long, long)>();
        var open = 0; // in the queue and not yet known to be behind a common one
        var waiting = new HashSet<string>(StringComparer.Ordinal);
        void Add(string id) { waiting.Add(id); var (level, time, _) = Look(id); queue.Enqueue(id, (-(long)level, -time)); }
        Add(a); Add(b); open = 2;
        var found = new List<string>();
        while (open > 0 && queue.TryDequeue(out var id, out _))
        {
            waiting.Remove(id);
            var f = flags[id];
            if ((f & Old) == 0) open--;
            var pass = f;
            if ((f & (A | B)) == (A | B) && (f & Old) == 0) { found.Add(id); pass |= Old; }
            foreach (var p in Look(id).Parents)
            {
                var had = flags.GetValueOrDefault(p);
                if ((had & pass) == pass) continue;
                flags[p] = had | pass;
                if (had == 0) { Add(p); if ((pass & Old) == 0) open++; }
                else
                {
                    // Still waiting, and now behind a common one; or already passed, which only happens when times lie.
                    if ((had & Old) == 0 && (pass & Old) != 0 && waiting.Contains(p)) open--;
                    else if (!waiting.Contains(p)) { Add(p); if ((flags[p] & Old) == 0) open++; }
                }
            }
        }
        return found.Where(x => (flags[x] & Old) == 0).OrderByDescending(x => Look(x).Time).FirstOrDefault();
    }
}
