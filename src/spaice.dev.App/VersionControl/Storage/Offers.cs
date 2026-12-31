using System.Security.Cryptography;

namespace VersionControl.Storage;

/// <summary>
/// Packs that came from somebody else, for commits that have not been read here yet: beside cg's own data, because
/// they may be there before that is. Nothing in them counts until a commit has been read with it and came out right.
/// </summary>
internal sealed class Offers(string gitDir) : IDisposable
{
    private static readonly TimeSpan Keep = TimeSpan.FromDays(1);

    /// <summary>No text or change is anywhere near this.</summary>
    private const int Most = 256 << 20;

    private List<Pack>? _packs;

    public static string FolderIn(string gitDir) => Path.Combine(gitDir, "cg-offers");
    private string Folder => FolderIn(gitDir);

    private List<Pack> Packs
    {
        get
        {
            if (_packs != null) return _packs;
            _packs = new();
            if (!Directory.Exists(Folder)) return _packs;
            foreach (var path in Directory.GetFiles(Folder, "*.pack").Order(StringComparer.Ordinal).Reverse())
                try { _packs.Add(new Pack(path)); }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { /* then it is no help */ }
            return _packs;
        }
    }

    /// <summary>What somebody says an entry is, whole as it was sent; a text is what its name says.</summary>
    public byte[]? Get(string id, params PackKind[] kinds)
    {
        byte[] name;
        try { name = Pack.NameOf(id); } catch (CgException) { return null; }
        foreach (var p in Packs)
        {
            if (p.Find(name) is not (>= 0 and var at) || !kinds.Contains(p.Kind(at)) || p.Plain(at) is not (>= 0 and <= Most)) continue;
            try
            {
                var plain = p.Read(at);
                if (SHA256.HashData(plain).AsSpan().SequenceEqual(p.Kind(at) == PackKind.Object ? name : p.Sum(at))) return plain;
            }
            catch (Exception e) when (e is InvalidDataException or IOException) { /* another one may have it */ }
        }
        return null;
    }

    /// <summary>Takes a pack in, if it is one.</summary>
    public static void Add(string gitDir, string file)
    {
        using (var p = new Pack(file))
            if (!p.IndexIsWhole) throw new InvalidDataException("its index is damaged");
        var folder = FolderIn(gitDir);
        Directory.CreateDirectory(folder);
        Files.Move(file, Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Ids.New('p')}.pack"));
    }

    /// <summary>A file in the same place, for a pack that is still coming in.</summary>
    public static string NewFile(string gitDir)
    {
        var folder = FolderIn(gitDir);
        Directory.CreateDirectory(folder);
        foreach (var old in Directory.GetFiles(folder).Where(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > Keep))
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next time */ }
        return Path.Combine(folder, Ids.New('t') + ".part");
    }

    /// <summary>Lets go of the packs, and removes those that have nothing left to give or that nobody has come for.</summary>
    public void Tidy(Func<string, bool> known)
    {
        bool Known(string id) { try { return known(id); } catch (CgException) { return true; } } // no name of anything
        var done = Packs.Where(p => DateTime.UtcNow - File.GetLastWriteTimeUtc(p.Path) > Keep || Enumerable.Range(0, p.Count).All(i => Known(p.Kind(i) == PackKind.Object ? Convert.ToHexStringLower(p.Name(i)) : Pack.IdOf(p.Name(i))))).Select(p => p.Path).ToList();
        Dispose();
        foreach (var path in done)
            try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next time */ }
    }

    public void Dispose()
    {
        foreach (var p in _packs ?? []) p.Dispose();
        _packs = null;
    }
}
