namespace VersionControl.Git;

/// <summary>Consolidated object count, unreachable objects removed, retired pack pairs and new pack size.</summary>
internal sealed record GitRepackResult(int PackedObjects, int PrunedObjects, int RetiredPacks, long PackBytes);

internal sealed partial class GitStore
{
    /// <summary>Consolidates all objects into a verified pack. By default even unreachable
    /// objects are kept. Explicit pruning requires exclusive access against writers, including
    /// external Git processes. Readers may keep existing pack streams open.</summary>
    public GitRepackResult Repack(bool pruneUnreachable = false, CancellationToken cancellationToken = default) =>
        Consolidate(pruneUnreachable, cancellationToken);

    internal GitRepackResult Consolidate(bool prune, CancellationToken token, Action? afterPublication = null)
    {
        token.ThrowIfCancellationRequested();
        using var reservation = new MetadataTransaction();
        reservation.Reserve(Path.Combine(CommonDirectory, "lokad-repack"));
        string config = Path.Combine(CommonDirectory, "config");
        reservation.Reserve(config);
        var current = _layout.PreviewConfig(config);
        if (current.Configuration.LastOrDefault(e => e is
            { Section: "extensions", Subsection: null, Name: "preciousobjects" }) is { } precious &&
            RepositoryLayout.Boolean(precious.Value))
            throw new NotSupportedException("Cannot retire packs or loose objects with extensions.preciousObjects enabled.");
        string objects = Path.Combine(CommonDirectory, "objects");
        string packs = Path.Combine(objects, "pack");
        EnsureDirectory(objects);
        EnsureDirectory(packs);
        if (File.Exists(Path.Combine(packs, "multi-pack-index")) || Directory.Exists(Path.Combine(packs, "multi-pack-index.d")))
            throw new NotSupportedException("Remove the multi-pack-index before consolidating packs.");
        if (prune && (File.Exists(Path.Combine(objects, "info", "commit-graph")) ||
            Directory.Exists(Path.Combine(objects, "info", "commit-graphs"))))
            throw new NotSupportedException("Remove commit graphs before pruning unreachable objects.");

        // Snapshot names before writing the new pack. Never remove an
        // incoming pack or loose object added outside this inventory.
        var ids = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance);
        var loose = new List<string>();
        var retire = new List<string>();
        foreach (var directory in Directory.EnumerateDirectories(objects))
        {
            token.ThrowIfCancellationRequested();
            string prefix = Path.GetFileName(directory);
            if (prefix.Length != 2 || !prefix.All(char.IsAsciiHexDigitLower)) continue;
            EnsureRegular(directory);
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                string hex = prefix + Path.GetFileName(path);
                if (hex.Length != Format.ByteLength() * 2 || !hex.All(char.IsAsciiHexDigitLower)) continue;
                EnsureRegular(path);
                ids.Add(ObjectId.Parse(hex));
                loose.Add(path);
            }
        }
        foreach (var path in Directory.EnumerateFiles(packs, "pack-*.idx"))
        {
            token.ThrowIfCancellationRequested();
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length != 5 + Format.ByteLength() * 2 || !ObjectId.TryParse(name.AsSpan(5), out var hash) ||
                name != "pack-" + hash) throw new InvalidDataException("Unexpected pack file name.");
            string stem = Path.Combine(packs, name);
            EnsureRegular(path);
            EnsureRegular(stem + ".pack");
            foreach (var suffix in new[] { ".keep", ".promisor", ".mtimes", ".idx.lock" })
                if (File.Exists(stem + suffix)) throw new NotSupportedException("Protected or active pack detected.");
            using var indexFile = File.OpenHandle(path);
            var index = new PackIndex(indexFile, Format, 256L << 20, token);
            using var data = File.OpenRead(stem + ".pack");
            index.ValidatePack(data);
            ids.UnionWith(index.Find("", token));
            retire.Add(stem);
        }
        int count = ids.Count;
        if (prune)
        {
            var roots = ProtectedObjects(reservation, token);
            var retained = VisitObjects(roots, ObjectWalk.Reachable, null, token, _refs.ReadShallow(token));
            if (retained.Keys.Any(id => !ids.Contains(id))) throw new IOException("Object inventory changed during pruning.");
            ids.IntersectWith(retained.Keys);
        }
        using var result = new IncomingPack(this);
        using (var cursor = new PackStore.Cursor(_packs))
        {
            foreach (var id in ids.OrderBy(x => x, Comparer<ObjectId>.Create((a, b) => a.CompareDigest(b))))
            {
                token.ThrowIfCancellationRequested();
                using var obj = cursor.TryReadActiveOrCached(id, token, allowSnapshot: false) ?? _loose.TryRead(id, token) ??
                    cursor.TryRead(id, token, retainSnapshot: false) ?? throw new GitObjectNotFoundException(id);
                result.Add(obj, token);
            }
        }
        result.Prepare(token);
        result.Publish(token);
        afterPublication?.Invoke();
        token.ThrowIfCancellationRequested();

        // All retained IDs have been verified through the new index.
        // Once retirement starts, finish it even if cancellation arrives.
        int removed = 0;
        foreach (var stem in retire)
        {
            if (stem == result.PublishedBase) continue;
            using var guard = new GitLockFile(stem + ".idx");
            if (File.Exists(stem + ".keep")) throw new IOException("Pack became protected.");
            DeleteObjectFile(stem + ".idx");
            _packs.ForgetPack(stem + ".idx");
            DeleteObjectFile(stem + ".pack");
            DeleteObjectFile(stem + ".rev");
            DeleteObjectFile(stem + ".bitmap");
            removed++;
        }
        foreach (var path in loose)
        {
            EnsureRegular(Path.GetDirectoryName(path)!);
            DeleteObjectFile(path);
        }
        if (prune)
        {
            _trees.Clear();
            _comparisons.Clear();
            _treeBases.Clear();
            _commits.Clear();
            _blobs.Clear();
            _tags.Clear();
            _paths.Clear();
            _peeled = null;
            _mergedTargets = null;
            _ranges.Clear();
        }
        return new(ids.Count, count - ids.Count, removed, result.Bytes);
    }

    private static void DeleteObjectFile(string path)
    {
        // Git for Windows marks immutable object files read-only. Only clear
        // that bit for regular files being retired after pack publication.
        try { File.Delete(path); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint | FileAttributes.Directory))
                != FileAttributes.ReadOnly) throw;
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            File.Delete(path);
        }
    }

    private static void EnsureRegular(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException("Maintenance cannot follow filesystem links.");
    }

    private HashSet<ObjectId> ProtectedObjects(MetadataTransaction reservation, CancellationToken token)
    {
        if (ReferenceStorage == GitReferenceStorage.Files) reservation.Reserve(Path.Combine(CommonDirectory, "packed-refs"));
        reservation.Reserve(Path.Combine(CommonDirectory, "shallow"));
        var roots = new HashSet<ObjectId>(_refs.ReadShallow(token), ObjectId.DigestComparer.Instance);
        var repositories = new List<string> { CommonDirectory };
        string linked = Path.Combine(CommonDirectory, "worktrees");
        if (Directory.Exists(linked))
        {
            EnsureRegular(linked);
            repositories.AddRange(Directory.EnumerateDirectories(linked));
        }

        foreach (var path in repositories)
        {
            token.ThrowIfCancellationRequested();
            EnsureRegular(path);
            var checkout = Open(path);
            if (checkout.CommonDirectory != CommonDirectory || checkout.GitDirectory != path)
                throw new InvalidDataException("Inconsistent worktree storage.");
            checkout.CheckNoIntegration();
            if (ReferenceStorage == GitReferenceStorage.Files) reservation.Reserve(Path.Combine(path, "HEAD"));
            else checkout._refs.ProtectRoots(reservation, roots, token);
            string index = Path.Combine(path, "index");
            reservation.Reserve(index);
            var head = checkout.FindReference("HEAD", token) ?? throw new InvalidDataException("Missing worktree HEAD.");
            if (head.Id.HasValue) roots.Add(head.Id.Value);
            foreach (var reference in checkout.EnumerateReferences(token))
                if (reference.Id.HasValue) roots.Add(reference.Id.Value);
            foreach (var entry in WorktreeIndex.Read(index, Format, token, roots).Entries)
                if (entry.File.Mode != GitFileMode.GitLink) roots.Add(entry.File.Id);
            foreach (string name in new[] { "ORIG_HEAD", "FETCH_HEAD", "AUTO_MERGE", "BISECT_HEAD" })
                AddRecords(Path.Combine(path, name), log: false);
            var logs = Path.Combine(path, "logs");
            if (Directory.Exists(logs)) AddLogs(logs, 0);
        }
        return roots;

        void AddLogs(string directory, int depth)
        {
            if (depth > 256) throw new NotSupportedException("Reflog directory tree is too deep.");
            EnsureRegular(directory);
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (Directory.Exists(entry)) AddLogs(entry, depth + 1);
                else AddRecords(entry, log: true);
            }
        }

        void AddRecords(string path, bool log)
        {
            if (!File.Exists(path)) return;
            EnsureRegular(path);
            int length = Format.ByteLength() * 2;
            using var stream = File.OpenRead(path);
            byte[] buffer = new byte[8192];
            int at = 0;
            Span<byte> prefix = stackalloc byte[129];
            int required = log ? 2 * length + 1 : length;
            int n;
            while ((n = stream.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                foreach (byte value in buffer.AsSpan(0, n))
                {
                    if (value == '\n')
                    {
                        if (at < required) throw new InvalidDataException("Truncated reachability record.");
                        at = 0;
                        continue;
                    }
                    if (at >= required) continue;
                    prefix[at++] = value;
                    if (at != required) continue;
                    Add(prefix[..length]);
                    if (log)
                    {
                        if (prefix[length] != ' ') throw new InvalidDataException("Malformed reflog entry.");
                        Add(prefix[(length + 1)..required]);
                    }
                }
            }
            if (at != 0 && at < required) throw new InvalidDataException("Truncated reachability record.");
        }

        void Add(ReadOnlySpan<byte> hex)
        {
            if (!hex.ContainsAnyExcept((byte)'0')) return;
            if (!ObjectId.TryParse(System.Text.Encoding.ASCII.GetString(hex), out var id))
                throw new InvalidDataException("Malformed reachability record.");
            roots.Add(id);
        }
    }
}
