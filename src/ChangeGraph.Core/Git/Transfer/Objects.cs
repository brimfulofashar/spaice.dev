using System.Text;
using Lokad.Git;

namespace ChangeGraph.Git.Transfer;

internal readonly record struct TreeItem(string Name, int Mode, ObjectId Id)
{
    public bool IsTree => Mode == 0x4000;
    /// <summary>A commit of another repository: only its name is here.</summary>
    public bool IsLink => Mode == 0xE000;
}

internal sealed record CommitLinks(ObjectId Tree, ObjectId[] Parents, long Time);

/// <summary>
/// Reads git objects for a transfer. It looks only at what links them: old histories have dates and names that are written
/// wrong, and those have to be handed on as they are.
/// </summary>
internal sealed class ObjectReader : IDisposable
{
    private readonly PackStore _packs;
    private readonly LooseStore _loose;
    private readonly PackStore.Cursor _cursor;
    private readonly Func<ObjectId, GitObject?>? _incoming;
    private readonly Dictionary<ObjectId, CommitLinks> _commits = new(ObjectId.DigestComparer.Instance);
    private readonly Dictionary<ObjectId, TreeItem[]> _trees = new(ObjectId.DigestComparer.Instance);
    private int _items;

    /// <param name="incoming">Objects that have arrived and are not in the repository yet.</param>
    public ObjectReader(Repository repo, Func<ObjectId, GitObject?>? incoming = null)
    {
        var objects = Path.Combine(repo.CommonDirectory, "objects");
        _packs = new PackStore(objects, repo.Format, fullVerification: false);
        _loose = new LooseStore(objects, repo.Format);
        _cursor = new PackStore.Cursor(_packs);
        _incoming = incoming;
    }

    public void Dispose() => _cursor.Dispose();

    public GitObject? Open(ObjectId id)
        => _incoming?.Invoke(id) ?? _cursor.TryReadActiveOrCached(id, default, allowSnapshot: false) ?? _loose.TryRead(id, default) ?? _cursor.TryRead(id, default, retainSnapshot: false);

    /// <summary>Whether it is in the repository; what has arrived does not count.</summary>
    public bool Has(ObjectId id) => _cursor.Contains(id, default, _loose);

    public (GitObjectKind Kind, byte[] Bytes)? Read(ObjectId id)
    {
        using var o = Open(id);
        if (o == null) return null;
        var bytes = new byte[o.Kind == GitObjectKind.Blob ? 0 : o.Length];
        o.Content.Position = 0;
        o.Content.ReadExactly(bytes);
        return (o.Kind, bytes);
    }

    private byte[] Read(ObjectId id, GitObjectKind kind)
        => Read(id) is not { } o ? throw new InvalidDataException($"{kind} {id} is missing") : o.Kind == kind ? o.Bytes : throw new InvalidDataException($"{id} is not a {kind}");

    public CommitLinks Commit(ObjectId id) => _commits.TryGetValue(id, out var c) ? c : _commits[id] = CommitOf(Read(id, GitObjectKind.Commit));

    public TreeItem[] Tree(ObjectId id)
    {
        if (_trees.TryGetValue(id, out var t)) return t;
        if (_items > 2_000_000) { _trees.Clear(); _items = 0; }
        t = TreeOf(Read(id, GitObjectKind.Tree));
        _items += t.Length;
        return _trees[id] = t;
    }

    /// <summary>What a tag stands for in the end, with the tags on the way to it. Null when it is not here.</summary>
    public (ObjectId Id, GitObjectKind Kind, List<ObjectId> Tags)? Peel(ObjectId id)
    {
        var tags = new List<ObjectId>();
        while (Read(id) is { } o)
        {
            if (o.Kind != GitObjectKind.Tag) return (id, o.Kind, tags);
            tags.Add(id);
            id = TagOf(o.Bytes).Target;
        }
        return null;
    }

    // ---- what is in them ------------------------------------------------------------------------------

    private static ObjectId Id(string hex) => ObjectId.TryParse(hex, out var id) ? id : throw new InvalidDataException("A git object names another one wrongly");

    public static CommitLinks CommitOf(byte[] bytes)
    {
        var parents = new List<ObjectId>();
        ObjectId? tree = null;
        long time = 0;
        var rest = bytes.AsSpan();
        while (rest.Length > 0)
        {
            var end = rest.IndexOf((byte)'\n');
            var line = end < 0 ? rest : rest[..end];
            if (line.Length == 0) break;
            if (line.StartsWith("tree "u8) && tree == null) tree = Id(Encoding.ASCII.GetString(line[5..]));
            else if (line.StartsWith("parent "u8)) parents.Add(Id(Encoding.ASCII.GetString(line[7..])));
            else if (line.StartsWith("committer "u8))
            {
                var words = Encoding.Latin1.GetString(line[(line.LastIndexOf((byte)'>') + 1)..]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length > 0 && long.TryParse(words[0], out var t)) time = t;
                break;
            }
            if (end < 0) break;
            rest = rest[(end + 1)..];
        }
        return new(tree ?? throw new InvalidDataException("A commit without files"), parents.ToArray(), time);
    }

    public static TreeItem[] TreeOf(byte[] bytes)
    {
        var items = new List<TreeItem>();
        for (var at = 0; at < bytes.Length;)
        {
            var mode = 0;
            for (; at < bytes.Length && bytes[at] != ' '; at++) mode = bytes[at] is >= (byte)'0' and <= (byte)'7' && mode < 0x10000 ? mode * 8 + bytes[at] - '0' : throw Wrong();
            var name = bytes.AsSpan(Math.Min(++at, bytes.Length)).IndexOf((byte)0);
            if (name <= 0 || at + name + 21 > bytes.Length) throw Wrong();
            items.Add(new(Encoding.Latin1.GetString(bytes, at, name), mode, new ObjectId(bytes.AsSpan(at + name + 1, 20))));
            at += name + 21;
        }
        return items.ToArray();

        static InvalidDataException Wrong() => new("A folder in git is not written as it should be");
    }

    public static (ObjectId Target, GitObjectKind Kind) TagOf(byte[] bytes)
    {
        var lines = Encoding.Latin1.GetString(bytes).Split('\n', 3);
        if (lines.Length < 3 || !lines[0].StartsWith("object ", StringComparison.Ordinal) || !lines[1].StartsWith("type ", StringComparison.Ordinal)) throw new InvalidDataException("A tag that names nothing");
        return (Id(lines[0][7..]), lines[1][5..] switch
        {
            "commit" => GitObjectKind.Commit, "tree" => GitObjectKind.Tree, "blob" => GitObjectKind.Blob, "tag" => GitObjectKind.Tag,
            _ => throw new InvalidDataException("A tag of an unknown thing")
        });
    }
}
