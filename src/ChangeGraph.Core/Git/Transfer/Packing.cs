using Lokad.Git;

namespace ChangeGraph.Git.Transfer;

/// <summary>Writes packs, and takes in those that others have written.</summary>
internal static class Packing
{
    /// <summary>
    /// A pack with these objects, in a file that is gone when it is closed. What is stored as a difference to another object
    /// in it is taken over like that.
    /// </summary>
    /// <param name="offsets">Whether the reader knows differences that name the other object by its place, as all but very old ones do.</param>
    public static FileStream Write(Repository repo, ObjectReader read, IReadOnlySet<ObjectId> ids, bool offsets = true)
    {
        var file = Scratch.CreateFile(65536);
        try
        {
            Write(repo, read, ids, offsets, file);
            file.Position = 0;
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    public static void Write(Repository repo, ObjectReader read, IReadOnlySet<ObjectId> ids, bool offsets, FileStream file)
    {
        using var writer = new PackWriter(file, repo.Format, leaveOpen: true);
        var left = new HashSet<ObjectId>(ids, ObjectId.DigestComparer.Instance);
        var folder = Path.Combine(repo.CommonDirectory, "objects", "pack");
        foreach (var path in offsets && Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("pack-*.idx").OrderByDescending(f => f.Length).Select(f => f.FullName).ToList() : [])
        {
            if (left.Count == 0) break;
            PackIndex index;
            FileStream pack;
            try
            {
                using var handle = RepositoryFile.OpenRead(path);
                index = new PackIndex(handle, repo.Format, PackStore.CacheLimit, default, PackIndexMode.Read);
                pack = new FileStream(RepositoryFile.OpenRead(Path.ChangeExtension(path, ".pack"), FileShare.Read | FileShare.Delete), FileAccess.Read, 65536);
            }
            catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException) { continue; } // put together with others just now
            using (pack)
            {
                index.ValidatePack(pack);
                var places = (index.Count < left.Count ? index.Find("", default).Where(left.Contains) : left.Where(i => index.FindOffset(i) >= 0)).Select(index.FindOffset).Order().ToArray();
                if (places.Length == 0) continue;
                writer.ImportIndexed(pack, index, places, id => Array.BinarySearch(places, index.FindOffset(id)) >= 0, read.Open, default);
                left.RemoveWhere(i => index.FindOffset(i) >= 0);
            }
        }
        foreach (var id in left)
        {
            using var o = read.Open(id) ?? throw new InvalidDataException($"{id} is missing");
            writer.Add(o, default);
        }
        writer.Finish(default);
    }

    /// <summary>
    /// Takes in a pack from elsewhere: nothing of it can be seen before every object has been read, and all that the objects
    /// speak of is here.
    /// </summary>
    /// <param name="ends">Commits whose parents may be missing.</param>
    /// <returns>How many objects.</returns>
    public static int TakeIn(Repository repo, Stream pack, IReadOnlySet<ObjectId>? ends = null) => TakeIn(repo, pack, true, out _, ends);

    /// <param name="check">Whether to look at what the objects speak of.</param>
    /// <param name="as_">The pack it has become, without its ending; null when there was nothing in it.</param>
    public static int TakeIn(Repository repo, Stream pack, bool check, out string? as_, IReadOnlySet<ObjectId>? ends = null)
    {
        using var quarantine = new IncomingPack(repo);
        using var wire = new WirePack(repo, quarantine, default);
        wire.Ingest(pack);
        quarantine.Prepare(default);
        using var read = new ObjectReader(repo, wire.Find);
        if (check && quarantine.VerifiedStore is { } arrived)
        {
            var known = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);
            var ids = arrived.Find("", default).ToHashSet(ObjectId.DigestComparer.Instance);
            void Needs(ObjectId id, string what)
            {
                if (!ids.Contains(id) && known.Add(id) && !read.Has(id)) throw new InvalidDataException($"{what} {id} is spoken of, and missing");
            }
            foreach (var id in ids)
            {
                var (kind, bytes) = read.Read(id)!.Value;
                if (kind == GitObjectKind.Commit)
                {
                    var c = ObjectReader.CommitOf(bytes);
                    Needs(c.Tree, "the folder");
                    if (ends?.Contains(id) != true) foreach (var p in c.Parents) Needs(p, "the commit");
                }
                else if (kind == GitObjectKind.Tag) Needs(ObjectReader.TagOf(bytes).Target, "what a tag names,");
                else if (kind == GitObjectKind.Tree)
                    foreach (var item in ObjectReader.TreeOf(bytes))
                    {
                        // A name that would lead out of the folder, or into git's own.
                        if (item.Name is "." or ".." || item.Name.Contains('/') || item.Name.Equals(".git", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"a file is called '{item.Name}'");
                        if (!item.IsLink) Needs(item.Id, "the file");
                    }
            }
        }
        quarantine.Publish(default);
        as_ = quarantine.PublishedBase;
        return quarantine.Count;
    }
}
