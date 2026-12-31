using System.Security.Cryptography;

namespace VersionControl.Storage;

/// <summary>
/// The packs of a repository, plus what a command has made and not written yet. A command's new texts and changes stay
/// in memory until Flush, which writes them as one pack; anything that refers to them is written after that.
/// </summary>
internal sealed class DataPacks(string folder)
{
    /// <summary>More packs than this are put together.</summary>
    private const int Many = 24;

    /// <summary>New entries are written when they take this much memory, even in the middle of a command.</summary>
    private const long Enough = 256L << 20;

    private readonly List<Pack> _packs = new();
    private readonly Dictionary<string, (PackKind Kind, byte[]? Plain, byte[]? Raw)> _new = new(StringComparer.Ordinal);
    private long _newBytes;
    private bool _loaded;

    public string Folder => folder;

    /// <summary>Packs that cannot be read, and why.</summary>
    public List<(string Path, string Why)> Damaged { get; } = new();

    public IReadOnlyList<Pack> Packs { get { Load(); return _packs; } }

    private void Load() { if (!_loaded) Reload(); }

    /// <summary>Opens the packs others have written since, and lets go of those that are gone. True when there was any difference.</summary>
    public bool Reload()
    {
        _loaded = true;
        var any = false;
        for (var attempt = 0; ; attempt++)
        {
            var paths = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.pack").ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
            foreach (var gone in _packs.Where(p => !paths.Contains(p.Path)).ToList()) { gone.Dispose(); _packs.Remove(gone); any = true; }
            Damaged.Clear();
            var missed = false;
            foreach (var path in paths.Where(p => _packs.All(x => x.Path != p)))
            {
                try { _packs.Add(new Pack(path)); any = true; }
                catch (FileNotFoundException) { missed = true; } // put together with others just now
                catch (InvalidDataException e) { Damaged.Add((path, e.Message)); }
                catch (UnauthorizedAccessException e)
                {
                    // Windows still lists a removed file while someone has it open; what it held is in another pack.
                    if (File.Exists(path)) Damaged.Add((path, e.Message)); else missed = attempt < 2;
                }
            }
            if (!missed || attempt >= 10) break;
            Thread.Sleep(5 * attempt);
        }
        // What is looked for is mostly in the biggest one.
        _packs.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : string.CompareOrdinal(a.Path, b.Path));
        return any;
    }

    private (Pack Pack, int At)? Find(string id)
    {
        Load();
        var name = Pack.NameOf(id);
        foreach (var p in _packs) if (p.Find(name) is >= 0 and var at) return (p, at);
        return null;
    }

    public bool Has(string id) => _new.ContainsKey(id) || Find(id) != null;

    /// <summary>An entry unpacked, or null when there is none.</summary>
    public byte[]? Get(string id)
        => _new.TryGetValue(id, out var fresh) ? fresh.Plain ?? Pack.Unpack(fresh.Raw!) : From(id, (p, at) => p.Read(at));

    /// <summary>An entry as it is stored (zlib), or null.</summary>
    public byte[]? GetRaw(string id)
        => _new.TryGetValue(id, out var fresh) ? fresh.Raw ?? Pack.Compress(fresh.Plain!) : From(id, (p, at) => p.Raw(at));

    private byte[]? From(string id, Func<Pack, int, byte[]> read)
    {
        var found = Find(id);
        // Another command may have put packs together since this one looked.
        if (found == null && (!Reload() || (found = Find(id)) == null)) return null;
        try { return read(found.Value.Pack, found.Value.At); }
        catch (InvalidDataException)
        {
            // There may be a good copy in another pack.
            var name = Pack.NameOf(id);
            foreach (var p in _packs.Where(p => p != found.Value.Pack))
                if (p.Find(name) is >= 0 and var at && p.IsWhole(at)) return read(p, at);
            throw new CgException($"{(id.Length == 64 ? "The text" : "The change")} {Ids.Short(id)} is damaged on the disk. 'cg verify' says what it affects, 'cg verify --repair' tries to get it back.");
        }
    }

    public void Add(string id, PackKind kind, byte[]? plain, byte[]? raw = null)
    {
        if (Has(id)) return;
        Replace(id, kind, plain, raw);
    }

    /// <summary>Adds an entry even when there is a (damaged) one of that name.</summary>
    public void Replace(string id, PackKind kind, byte[]? plain, byte[]? raw = null)
    {
        _new[id] = (kind, plain, raw);
        _newBytes += (plain ?? raw)!.Length;
        if (_newBytes > Enough) Flush();
    }

    public IEnumerable<string> ChangeIds(bool resolutions = false)
    {
        Load();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool Wanted(PackKind k) => k == PackKind.Resolution || !resolutions && k == PackKind.Change;
        foreach (var (id, e) in _new) if (Wanted(e.Kind) && seen.Add(id)) yield return id;
        foreach (var p in _packs.ToList())
            for (var i = 0; i < p.Count; i++)
                if (Wanted(p.Kind(i)) && Pack.IdOf(p.Name(i)) is var id && seen.Add(id)) yield return id;
    }

    /// <summary>Writes what is new. It is on the disk when this returns.</summary>
    public void Flush()
    {
        if (_new.Count == 0) return;
        Load();
        var entries = _new.ToList().AsParallel().AsOrdered().Select(e =>
        {
            var plain = e.Value.Plain ?? Pack.Unpack(e.Value.Raw!);
            return new Pack.Entry(Pack.NameOf(e.Key), e.Value.Kind, e.Value.Raw ?? Pack.Compress(plain), plain.Length, SHA256.HashData(plain));
        }).ToList();
        _packs.Add(new Pack(Pack.Write(folder, entries)));
        Forget();
    }

    /// <summary>Lets go of all files; they are opened again when needed.</summary>
    public void Close()
    {
        foreach (var p in _packs) p.Dispose();
        _packs.Clear();
        _loaded = false;
    }

    /// <summary>An entry as it can be put into another pack, or null.</summary>
    public Pack.Entry? Entry(string id)
    {
        if (!_new.ContainsKey(id) && (Find(id) ?? (Reload() ? Find(id) : null)) is { } found && found.Pack.IsWhole(found.At))
            return new Pack.Entry(Pack.NameOf(id), found.Pack.Kind(found.At), found.Pack.Raw(found.At), found.Pack.Plain(found.At), found.Pack.Sum(found.At).ToArray());
        return !_new.TryGetValue(id, out var fresh) ? null : Pack.Make(id, fresh.Kind, fresh.Plain ?? Pack.Unpack(fresh.Raw!));
    }

    /// <summary>How many bytes an entry takes in a pack, about.</summary>
    public long Size(string id) => _new.TryGetValue(id, out var fresh) ? fresh.Raw?.Length ?? fresh.Plain!.Length : Find(id) is { } found ? found.Pack.Stored(found.At) : 0;

    /// <summary>Drops an entry that is new and not written.</summary>
    public void Drop(string id) => _new.Remove(id);

    /// <summary>Drops what is new and not written.</summary>
    public void Forget()
    {
        _new.Clear();
        _newBytes = 0;
    }

    /// <summary>Puts small packs together when there are many. Only with the repository locked.</summary>
    public void Tidy(bool all = false)
    {
        Flush();
        if (_packs.Count <= (all ? 1 : Many)) return;
        var chosen = new List<Pack>();
        long size = 0;
        // Each time a pack is copied, it ends up in one at least half again as big: every entry is copied a few times at most.
        foreach (var p in _packs.OrderBy(p => p.Size))
        {
            if (!all && chosen.Count >= Many / 2 && p.Size > size / 2) break;
            chosen.Add(p);
            size += p.Size;
        }
        if (chosen.Count < 2 || chosen.Any(p => !p.IndexIsWhole)) return;
        try { Merge(chosen); }
        catch (InvalidDataException) { /* something in them is damaged: they stay as they are for 'cg verify' */ }
    }

    /// <summary>Copies packs into one and removes them. Entries for which <paramref name="keep"/> is false are left out.</summary>
    public void Merge(List<Pack> packs, Func<Pack, int, bool>? keep = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        IEnumerable<Pack.Entry> Entries()
        {
            foreach (var p in packs)
                for (var i = 0; i < p.Count; i++)
                {
                    if (keep != null && !keep(p, i) || !seen.Add(Convert.ToHexString(p.Name(i)))) continue;
                    yield return new Pack.Entry(p.Name(i).ToArray(), p.Kind(i), p.Raw(i), p.Plain(i), p.Sum(i).ToArray());
                }
        }
        var merged = new Pack(Pack.Write(folder, Entries()));
        foreach (var p in packs)
        {
            _packs.Remove(p);
            p.Dispose();
            try { Files.Delete(p.Path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use; what it holds is in the new one as well */ }
        }
        _packs.Add(merged);
        Reload();
    }
}
