using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace VersionControl.Engine;

/// <summary>
/// Keeps worked-out stages, in memory and in .cg/cache. The name of a file there says which changes it was made from
/// and by which version of cg with which grammars, so what is found is right; anything that does not read well is
/// worked out again.
/// </summary>
internal sealed class SnapshotCache(RepoStore store, LanguageRegistry languages)
{
    private const int Keep = 12, KeepInMemory = 6;
    private static readonly byte[] Magic = "CGSTAGE1"u8.ToArray();

    private readonly List<(string Key, Stage Stage)> _recent = new();
    private string? _folder;
    public bool OnDisk { get; set; } = true;

    /// <summary>The cache of this version of cg with these grammars.</summary>
    private string Folder => _folder ??= Path.Combine(store.CacheDir, VersionOf(languages), "snapshots");

    public static string VersionOf(LanguageRegistry languages) => typeof(SnapshotCache).Module.ModuleVersionId.ToString("N")[..12] + "-" + languages.Fingerprint;

    /// <summary>Names what the tests showed of its code.</summary>
    public static string SeenOf(RepoStore store) => Resolve.SeenTypes.Load(Path.Combine(store.Dir, Resolve.SeenTypes.FileName)).Version;

    /// <summary>How the files of a repository split into units and tokens.</summary>
    public static Resolve.CodeCache CodeOf(RepoStore store, LanguageRegistry languages) => new(Path.Combine(store.CacheDir, VersionOf(languages), "code"), Path.Combine(store.Dir, Resolve.SeenTypes.FileName));

    /// <summary>The code graph as it was last worked out.</summary>
    public static Resolve.CodeGraph GraphOf(RepoStore store, LanguageRegistry languages) => new(Path.Combine(store.CacheDir, VersionOf(languages), "graph"));

    /// <summary>A name for a set of changes, whatever their order.</summary>
    public static string KeyOf(IReadOnlyCollection<string> ids)
    {
        UInt128 sum = 0, other = 0;
        Span<byte> hash = stackalloc byte[32];
        Span<byte> text = stackalloc byte[128];
        foreach (var id in ids)
        {
            var n = Encoding.UTF8.GetBytes(id, text);
            SHA256.HashData(text[..n], hash);
            sum += BitConverter.ToUInt128(hash);
            other += BitConverter.ToUInt128(hash[16..]);
        }
        return $"{ids.Count}-{sum:x32}{other:x32}";
    }

    public Stage? Get(string key, int count)
    {
        var at = _recent.FindIndex(r => r.Key == key);
        if (at >= 0)
        {
            var hit = _recent[at];
            _recent.RemoveAt(at);
            _recent.Add(hit);
            return hit.Stage;
        }
        if (count == 0 || !OnDisk) return null;
        return Load(Path.Combine(Folder, key)) is { } stage ? Remember(key, stage) : null;
    }

    private Stage Remember(string key, Stage stage)
    {
        _recent.Add((key, stage));
        if (_recent.Count > KeepInMemory) _recent.RemoveAt(0);
        return stage;
    }

    /// <summary>Lets go of what was made from changes that turned out not to be right.</summary>
    public void Forget(string key)
    {
        _recent.RemoveAll(r => r.Key == key);
        if (OnDisk) Files.Delete(Path.Combine(Folder, key));
    }

    public void Put(string key, Stage stage, bool onDisk)
    {
        Remember(key, stage);
        if (onDisk && OnDisk) Save(Path.Combine(Folder, key), stage);
    }

    /// <summary>The biggest known stage that the other changes of a set can be added to.</summary>
    public Stage? Nearest(HashSet<string> set, Func<HashSet<string>, HashSet<string>, (long, string), bool> fits)
    {
        var best = _recent.Select(r => r.Stage).Where(s => s.Snap.ChangeSet.Count > 0 && s.Snap.ChangeSet.Count < set.Count && s.Snap.ChangeSet.IsSubsetOf(set) && fits(set, s.Snap.ChangeSet, s.Last)).MaxBy(s => s.Snap.ChangeSet.Count);
        var least = best?.Snap.ChangeSet.Count ?? 0;
        foreach (var (path, count) in Stored().Where(f => f.Count < set.Count && f.Count > least + 50).OrderByDescending(f => f.Count))
        {
            if (Ids(path, count) is not { } ids || !ids.Set.IsSubsetOf(set) || !fits(set, ids.Set, ids.Last)) continue;
            if (Load(path) is { } stage) return Remember(Path.GetFileName(path), stage);
        }
        return best;
    }

    private IEnumerable<(string Path, int Count)> Stored()
        => OnDisk && Directory.Exists(Folder)
            ? Directory.GetFiles(Folder).Select(f => (f, int.TryParse(Path.GetFileName(f).Split('-')[0], out var n) && !Files.IsPartial(f) ? n : 0)).Where(f => f.Item2 > 0)
            : Array.Empty<(string, int)>();

    // ---- on disk: magic, length of the ids, ids, the rest compressed, SHA-256 of all that ------------------

    private static (HashSet<string> Set, (long, string) Last)? Ids(string path, int count)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var r = new BinaryReader(s);
            if (!r.ReadBytes(8).AsSpan().SequenceEqual(Magic)) return null;
            r.ReadInt32();
            var last = (r.ReadInt64(), r.ReadString());
            var n = r.ReadInt32();
            if (n != count) return null;
            var ids = new HashSet<string>(n);
            for (var i = 0; i < n; i++) ids.Add(r.ReadString());
            return (ids, last);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static Stage? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = Files.Read(path);
            if (bytes.Length < 48 || !bytes.AsSpan(0, 8).SequenceEqual(Magic) || !SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32)).AsSpan().SequenceEqual(bytes.AsSpan(bytes.Length - 32))) return null;
            var head = BitConverter.ToInt32(bytes, 8);
            var stage = new Stage();
            var snap = stage.Snap;
            using (var r = new BinaryReader(new MemoryStream(bytes, 12, head)))
            {
                stage.Last = (r.ReadInt64(), r.ReadString());
                for (var n = r.ReadInt32(); n > 0; n--) snap.Applied.Add(r.ReadString());
            }
            snap.ChangeSet.UnionWith(snap.Applied);
            var plain = Pack.Unpack(bytes[(12 + head)..^32]);
            using (var r = new BinaryReader(new MemoryStream(plain)))
            {
                var names = new string[r.ReadInt32()];
                for (var i = 0; i < names.Length; i++) names[i] = r.ReadString();
                string? Opt() => r.Read7BitEncodedInt() is > 0 and var i ? names[i - 1] : null;
                string Name() => Opt() ?? "";
                foreach (var _ in snap.Applied) stage.Made.Add((r.ReadInt64(), Name(), Name()));
                for (var n = r.ReadInt32(); n > 0; n--) { var p = Name(); snap.Files[p] = Name(); snap.FileLanguage[p] = Opt(); snap.Known(p, Convert.ToHexStringLower(r.ReadBytes(20))); }
                var units = r.ReadInt32();
                snap.Units.EnsureCapacity(units);
                for (; units > 0; units--)
                {
                    var u = new UnitState { Id = Name(), Kind = Name(), Name = Name(), Path = Name(), Parent = Opt(), CreatedBy = Name(), LastEditBy = Opt(), LastTouchBy = Opt(), NameIntroducedBy = Name(), Text = r.ReadString() };
                    snap.Units[u.Id] = u;
                }
                for (var n = r.ReadInt32(); n > 0; n--) snap.Conflicts.Add(new ConflictInfo { Unit = Name(), Path = Name(), Name = Name(), ChangeA = Name(), ChangeB = Name() });
                for (var n = r.ReadInt32(); n > 0; n--)
                {
                    var by = snap.Editors[Name()] = new List<string>(1);
                    for (var k = r.Read7BitEncodedInt(); k > 0; k--) by.Add(Name());
                }
                for (var n = r.ReadInt32(); n > 0; n--) snap.Links[Name()] = Name();
                for (var n = r.ReadInt32(); n > 0; n--) snap.LinkLog.Add((Name(), Name(), Name()));
                for (var n = r.ReadInt32(); n > 0; n--)
                {
                    var rename = new PendingRename(Name(), Name(), Name(), Name());
                    for (var k = r.ReadInt32(); k > 0; k--) rename.Names.Add(Name());
                    for (var k = r.ReadInt32(); k > 0; k--) rename.Suspects.Add(Name());
                    stage.Renames.Add(rename);
                }
            }
            // The ones not used for longest go first.
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return stage;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException or FormatException) { return null; }
    }

    private void Save(string path, Stage stage)
    {
        var snap = stage.Snap;
        var names = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        using var body = new MemoryStream();
        using (var w = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true))
        {
            void Name(string? s)
            {
                if (s == null) { w.Write7BitEncodedInt(0); return; }
                if (!index.TryGetValue(s, out var i)) { index[s] = i = names.Count + 1; names.Add(s); }
                w.Write7BitEncodedInt(i);
            }
            foreach (var (ticks, origin, group) in stage.Made) { w.Write(ticks); Name(origin); Name(group); }
            w.Write(snap.Files.Count);
            snap.Hashes();
            foreach (var (p, root) in snap.Files) { Name(p); Name(root); Name(snap.FileLanguage.GetValueOrDefault(p)); w.Write(Convert.FromHexString(snap.HashOf(p)!)); }
            w.Write(snap.Units.Count);
            foreach (var u in snap.Units.Values) { Name(u.Id); Name(u.Kind); Name(u.Name); Name(u.Path); Name(u.Parent); Name(u.CreatedBy); Name(u.LastEditBy); Name(u.LastTouchBy); Name(u.NameIntroducedBy); w.Write(u.Text); }
            w.Write(snap.Conflicts.Count);
            foreach (var c in snap.Conflicts) { Name(c.Unit); Name(c.Path); Name(c.Name); Name(c.ChangeA); Name(c.ChangeB); }
            w.Write(snap.Editors.Count);
            foreach (var (unit, by) in snap.Editors) { Name(unit); w.Write7BitEncodedInt(by.Count); foreach (var id in by) Name(id); }
            w.Write(snap.Links.Count);
            foreach (var (a, b) in snap.Links) { Name(a); Name(b); }
            w.Write(snap.LinkLog.Count);
            foreach (var (a, b, c) in snap.LinkLog) { Name(a); Name(b); Name(c); }
            w.Write(stage.Renames.Count);
            foreach (var r in stage.Renames)
            {
                Name(r.Unit); Name(r.Old); Name(r.New); Name(r.Change);
                w.Write(r.Names.Count);
                foreach (var n in r.Names) Name(n);
                w.Write(r.Suspects.Count);
                foreach (var n in r.Suspects) Name(n);
            }
        }
        using var file = new MemoryStream();
        using (var w = new BinaryWriter(file, Encoding.UTF8, leaveOpen: true))
        {
            using var head = new MemoryStream();
            using (var h = new BinaryWriter(head, Encoding.UTF8, leaveOpen: true))
            {
                h.Write(stage.Last.Ticks);
                h.Write(stage.Last.Id);
                h.Write(snap.Applied.Count);
                foreach (var id in snap.Applied) h.Write(id);
            }
            w.Write(Magic);
            w.Write((int)head.Length);
            w.Write(head.ToArray());
            w.Flush();
            using (var z = new ZLibStream(file, CompressionLevel.Fastest, leaveOpen: true))
            using (var n = new BinaryWriter(z, Encoding.UTF8))
            {
                n.Write(names.Count);
                foreach (var s in names) n.Write(s);
                n.Flush();
                body.Position = 0;
                body.CopyTo(z);
            }
        }
        file.Write(SHA256.HashData(file.GetBuffer().AsSpan(0, (int)file.Length)));
        // It only saves time: a full disk must not stop a command.
        try
        {
            Files.Write(path, file.ToArray(), durable: false);
            var old = Directory.GetFiles(Folder).OrderByDescending(File.GetLastWriteTimeUtc).Skip(Keep);
            foreach (var f in old) File.Delete(f);
            // What other versions of cg left.
            var mine = Path.GetFileName(Path.GetDirectoryName(Folder)!);
            foreach (var d in Directory.GetDirectories(store.CacheDir).Where(d => Path.GetFileName(d) != mine)) Directory.Delete(d, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
