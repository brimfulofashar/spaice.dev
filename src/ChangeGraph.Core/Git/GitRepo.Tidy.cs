using ChangeGraph.Git.Transfer;
using ChangeGraph.Storage;
using Lokad.Git;

namespace ChangeGraph.Git;

// Every push brings a pack, and every recording a few files: from time to time they are put together.
public sealed partial class GitRepo
{
    private const int ManyFiles = 3000, ManyPacks = 30;

    /// <summary>
    /// Puts objects in files of their own and small packs into one pack, when there are many. Nothing is thrown away, not
    /// even what no branch leads to any more.
    /// </summary>
    /// <returns>How many files are gone.</returns>
    public int Tidy(bool always = false)
    {
        var objects = Path.Combine(Dir, "objects");
        var folder = Path.Combine(objects, "pack");
        // Names are spread evenly: one folder of 256 tells about all.
        var one = Path.Combine(objects, "17");
        var packs = Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles("pack-*.idx") : [];
        if (!always && packs.Length <= ManyPacks && (!Directory.Exists(one) || Directory.EnumerateFiles(one).Skip(ManyFiles / 256).FirstOrDefault() == null)) return 0;
        // Git keeps a list of its own about these.
        if (File.Exists(Path.Combine(folder, "multi-pack-index")) || Directory.Exists(Path.Combine(folder, "multi-pack-index.d")) || Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.promisor").Any()) return 0;
        FileStream busy;
        try { busy = new FileStream(Path.Combine(Dir, "cg-tidy.lock"), new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.DeleteOnClose }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } // somebody is at it
        using (busy)
        {
            // Packs that are bigger than all the smaller ones together stay as they are, so that each object is copied a few times at most.
            var bySize = packs.Where(p => !File.Exists(Path.ChangeExtension(p.FullName, ".keep")) && File.Exists(Path.ChangeExtension(p.FullName, ".pack")))
                .Select(p => (Stem: p.FullName[..^4], Size: new FileInfo(Path.ChangeExtension(p.FullName, ".pack")).Length)).OrderBy(p => p.Size).ToList();
            while (bySize.Count > 0 && bySize[^1].Size > 2 * bySize.SkipLast(1).Sum(p => p.Size)) bySize.RemoveAt(bySize.Count - 1);
            if (bySize.Count < 2) bySize.Clear();
            var ids = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);
            var files = new List<string>();
            foreach (var prefix in Directory.EnumerateDirectories(objects).Where(d => Path.GetFileName(d) is { Length: 2 } n && n.All(char.IsAsciiHexDigitLower)))
                foreach (var file in Directory.EnumerateFiles(prefix))
                    if (ObjectId.TryParse(Path.GetFileName(prefix) + Path.GetFileName(file), out var id)) { ids.Add(id); files.Add(file); }
            if (files.Count + bySize.Count < 2) return 0;
            try
            {
                foreach (var (stem, _) in bySize)
                {
                    using var handle = RepositoryFile.OpenRead(stem + ".idx");
                    ids.UnionWith(new PackIndex(handle, _repo.Format, Lokad.Git.PackStore.CacheLimit, default).Find("", default));
                }
                using var read = new ObjectReader(_repo);
                using var pack = Packing.Write(_repo, read, ids);
                if (Packing.TakeIn(_repo, pack, check: false, as_: out var made) != ids.Count || made == null) return 0;
                // All of it has been read back from there. Whoever has one of the old ones open looks again when it is gone.
                foreach (var (stem, _) in bySize.Where(p => Path.GetFileName(p.Stem) != Path.GetFileName(made)))
                    foreach (var part in new[] { ".idx", ".pack", ".rev", ".bitmap", ".mtimes" }) Gone(stem + part);
                foreach (var file in files) Gone(file);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) { return 0; } // all is as it was, or there twice
            Reopen();
            return files.Count + bySize.Count;
        }

        static void Gone(string file)
        {
            try
            {
                if (!File.Exists(file)) return;
                if (OperatingSystem.IsWindows()) File.SetAttributes(file, FileAttributes.Normal); // git writes them read-only
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use: it is there twice, until the next time */ }
        }
    }
}
