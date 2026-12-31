namespace VersionControl.Git;

internal sealed partial class RefStore
{
    private const int MaxTableBytes = 32 * 1024 * 1024;
    private readonly PackedTable _table;

    private readonly RepositoryLayout _layout;
    private readonly string _packedPath;
    private readonly ReftableStack? _common, _private;
    // A pair often repeats both spellings. Only the caller that takes a
    // slot may use its mutable FileInfo objects. A busy slot is a miss.
    private LookupPaths? _recent, _other;

    private static readonly string[] Prefixes = ["refs/", "refs/tags/", "refs/heads/", "refs/remotes/"];

    private sealed class LookupPaths
    {
        internal readonly string Name;
        internal readonly RefName[] Candidates;
        internal readonly FileInfo[] Loose;
        internal (string? Text, GitReference? Direct) Recent;

        internal LookupPaths(string name, RepositoryLayout layout)
        {
            Name = name;
            bool qualified = name.StartsWith("refs/", StringComparison.Ordinal);
            Candidates = new RefName[qualified ? 1 : Prefixes.Length + 1];
            Loose = new FileInfo[qualified ? 1 : Prefixes.Length];
            for (int i = 0; i < Loose.Length; i++)
            {
                var full = Candidates[i] = new RefName(qualified ? name : Prefixes[i] + name);
                Loose[i] = new FileInfo(Path.Join(full.IsPrivate ? layout.GitDirectory : layout.CommonDirectory, full.Value));
            }
            if (!qualified) Candidates[^1] = new RefName(Candidates[^2].Value + "/HEAD");
        }
    }

    private LookupPaths? TakePaths(string name)
    {
        var item = Volatile.Read(ref _recent);
        if (item?.Name == name && Interlocked.CompareExchange(ref _recent, null, item) == item) return item;
        item = Volatile.Read(ref _other);
        if (item?.Name == name && Interlocked.CompareExchange(ref _other, null, item) == item) return item;
        return null;
    }

    private void ReturnPaths(LookupPaths item)
    {
        if (Interlocked.Exchange(ref _recent, item) is { } prev)
            Volatile.Write(ref _other, prev);
    }

    internal RefStore(RepositoryLayout layout, TimeProvider? clock = null)
    {
        _table = new PackedTable(clock ?? TimeProvider.System);
        _layout = layout;
        _packedPath = Path.Combine(layout.CommonDirectory, "packed-refs");
        if (layout.ReferenceStorage == GitReferenceStorage.Reftable)
        {
            _common = new(layout.CommonDirectory, layout.Format);
            if (layout.GitDirectory != layout.CommonDirectory) _private = new(layout.GitDirectory, layout.Format);
        }
    }

    private static Dictionary<string, GitReference> Combine(Dictionary<string, GitReference> common,
        Dictionary<string, GitReference>? local)
    {
        if (local == null) return common;
        var combined = new Dictionary<string, GitReference>(StringComparer.Ordinal);
        foreach (var pair in common)
            if (!new RefName(pair.Key).IsPrivate) combined.Add(pair.Key, pair.Value);
        foreach (var pair in local)
            if (new RefName(pair.Key).IsPrivate) combined.Add(pair.Key, pair.Value);
        return combined;
    }

    internal void CheckHistoryOverrides()
    {
        if (File.Exists(Path.Combine(_layout.CommonDirectory, "info", "grafts")))
            throw new NotSupportedException("History grafts are unsupported.");

        var replacements = Path.Combine(_layout.CommonDirectory, "refs", "replace");
        if ((Directory.Exists(replacements) && Directory.EnumerateFiles(replacements)
                .Any(path => ObjectId.TryParse(Path.GetFileName(path), out _))) ||
            new Files(this).HasReplacements())
            throw new NotSupportedException("Replacement objects are unsupported.");
    }

    internal GitReference? Root(string name) =>
        (_private ?? _common)?.References(default).GetValueOrDefault(name);

    internal void ProtectRoots(MetadataTransaction files, HashSet<ObjectId> roots, CancellationToken token)
    {
        if ((_private ?? _common) is not { } stack) return;
        var table = stack.Lock(files, token).Table;
        foreach (var reference in table.Refs.Values)
            if (reference.Id.HasValue) roots.Add(reference.Id.Value);
        foreach (var entry in table.Logs.Values)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Old.HasValue) roots.Add(entry.Old.Value);
            if (entry.New.HasValue) roots.Add(entry.New.Value);
        }
    }

    internal GitReference? Resolve(string name, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var files = new Files(this, token);
        Files.Candidates candidates = default;
        var matches = files.ReadCandidates(name, candidates);
        files.CheckPacked(matches);
        return files.Match(name, matches);
    }

    internal string? HeadBranch()
    {
        const string prefix = "refs/heads/";
        Files.Candidates candidates = default;
        var head = new Files(this).ReadCandidates("HEAD", candidates)[0];
        var target = head.Target.Value;
        return target.StartsWith(prefix, StringComparison.Ordinal) ? target[prefix.Length..] : null;
    }

    internal (GitReference? From, GitReference? To) ResolvePair(string from, string to, CancellationToken token)
    {
        var files = new Files(this, token);
        Files.Candidates first = default, second = default;
        var left = files.ReadCandidates(from, first);
        if (from == to)
        {
            files.CheckPacked(left);
            var match = files.Match(from, left);
            return (match, match);
        }
        var right = files.ReadCandidates(to, second);
        files.CheckPacked(left, right);
        return (files.Match(from, left), files.Match(to, right));
    }

    internal IEnumerable<GitReference> Enumerate(CancellationToken cancellationToken = default, bool tagsOnly = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        tagsOnly &= !_layout.FullVerification && _common == null;
        var files = new Files(this, cancellationToken);
        var names = new SortedSet<string>(Comparer<string>.Create(CompareNames));
        if (_common == null)
        {
            bool linked = _layout.GitDirectory != _layout.CommonDirectory;
            files.AddLooseNames(names, _layout.CommonDirectory, linked ? false : null, tagsOnly);
            if (linked && !tagsOnly)
                files.AddLooseNames(names, _layout.GitDirectory, true);
            // Once pack-refs replaces the packed table it can prune all loose names it
            // covered. Retain the loose values before opening that table, including
            // symbolic targets that may be resolved after the first yield.
            bool symbolic = files.SnapshotLoose(names);
            if (tagsOnly && symbolic)
            {
                // A symbolic tag may point to a branch or private ref.
                foreach (var reference in Enumerate(cancellationToken)) yield return reference;
                yield break;
            }
        }
        foreach (var name in files.Packed.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (name.StartsWith(tagsOnly ? "refs/tags/" : "refs/", StringComparison.Ordinal)) names.Add(name);
        }
        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (files.Resolve(new RefName(name)) is { } reference)
                yield return reference;
        }
    }

    // UTF-8 byte order is Unicode scalar order. The only difference from UTF-16
    // ordinal order is that supplementary characters follow all BMP characters.
    internal static int CompareNames(string left, string right)
    {
        int i = left.AsSpan().CommonPrefixLength(right);
        if (i == left.Length || i == right.Length)
            return left.Length - right.Length;
        if (char.IsHighSurrogate(left[i]) && right[i] > '\udfff')
            return 1;
        if (char.IsHighSurrogate(right[i]) && left[i] > '\udfff')
            return -1;
        return left[i] - right[i];
    }

    internal bool IsShallow(ObjectId id) => ReadShallow().Contains(id);

    internal IReadOnlySet<ObjectId> ReadShallow(CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(_layout.CommonDirectory, "shallow");
        if (!File.Exists(path))
            return System.Collections.Frozen.FrozenSet<ObjectId>.Empty;
        var shallow = new HashSet<ObjectId>();
        var text = MetadataFile.Read(path, MaxTableBytes).AsSpan();
        foreach (var range in text.Split('\n'))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = text[range].TrimEnd('\r');
            if (!line.IsEmpty)
                shallow.Add(ParseId(line, _layout.Format));
        }
        return shallow;
    }

    private static ObjectId ParseId(ReadOnlySpan<char> text, GitObjectFormat format)
    {
        if (!ObjectId.TryParse(text, out var id) || id.Format != format || !text.ContainsAnyExcept('0'))
            throw new InvalidDataException("Invalid reference object ID.");
        return id;
    }

    // A pair must resolve both endpoints from the same packed-refs snapshot.
    // Loose references are probed before opening the table.
    // Keep this mutable state local to one operation. Copying it would
    // let the two endpoints load different tables.
    private struct Files(RefStore store, CancellationToken token = default)
    {
        private Dictionary<string, GitReference>? _packed;
        private PackedTable.Snapshot? _checked;
        private Dictionary<string, string>? _loose;

        internal Dictionary<string, GitReference> Packed => _packed ??= ReadPacked();

        internal bool HasReplacements()
        {
            if (store._common != null || store._layout.FullVerification)
                return Packed.Keys.Any(name => name.StartsWith("refs/replace/", StringComparison.Ordinal));
            return HasTable(store._packedPath, cached: false) &&
                store._table.HasReplacements(store._packedPath, store._layout.Format);
        }

        [System.Runtime.CompilerServices.InlineArray(5)]
        internal struct Candidates
        {
            private Candidate _first;
        }

        internal readonly record struct Candidate(RefName Name, RefName Target, string? FirstTarget, GitReference? Loose);

        internal GitReference? Resolve(RefName name) => Resolve(Follow(name, ReadLoose(name)));

        private GitReference? Resolve(Candidate candidate)
        {
            var (name, target, firstTarget, loose) = candidate;
            if (loose != null) return loose;
            var packed = store._common == null && target.IsPrivate ? null :
                _checked != null ? _checked.GetValueOrDefault(target.Value) : Packed.GetValueOrDefault(target.Value);
            if (packed == null)
                return firstTarget is null ? null : new GitReference(name.Value, null, firstTarget);
            return firstTarget is null ? packed : new GitReference(name.Value, packed.Id, firstTarget, packed.PeeledId);
        }

        internal void CheckPacked(ReadOnlySpan<Candidate> first, ReadOnlySpan<Candidate> second = default)
        {
            if (store._layout.FullVerification || store._common != null || first.IsEmpty) return;
            if (first.Length == 1 && first[0].Loose != null && second.IsEmpty) return;
            token.ThrowIfCancellationRequested();
            _checked = store._table.CheckCandidates(store._packedPath, store._layout, token, first, second, out _packed);
        }

        internal GitReference? Match(string name, ReadOnlySpan<Candidate> candidates)
        {
            GitReference? match = null;
            foreach (var candidate in candidates)
            {
                if (Resolve(candidate) is not { } found) continue;
                if (match is not null) throw new AmbiguousRevisionException(name);
                match = found;
            }
            return match;
        }

        private Candidate Follow(RefName name, string? loose)
        {
            string? firstTarget = null;
            var current = name;
            HashSet<RefName>? visited = null;
            while (loose is not null && loose.StartsWith("ref:", StringComparison.Ordinal))
            {
                visited ??= [];
                if (!visited.Add(current) || visited.Count > 32)
                    throw new InvalidDataException("Cyclic or excessively deep symbolic reference.");
                current = RefName.FromStorage(loose[4..].TrimStart(' ', '\t'));
                firstTarget ??= current.Value;
                loose = ReadLoose(current);
            }
            var value = loose == null ? null : new GitReference(name.Value, ParseId(loose, store._layout.Format), firstTarget);
            return new Candidate(name, current, firstTarget, value);
        }

        internal bool SnapshotLoose(IEnumerable<string> names)
        {
            bool symbolic = false;
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                if (ReadLooseChecked(new RefName(name)) is { } value)
                {
                    symbolic |= value.StartsWith("ref:", StringComparison.Ordinal);
                    values.Add(name, value);
                }
            }
            _loose = values;
            return symbolic;
        }

        // A concurrent pack-refs publishes the table before deleting loose
        // refs. Follow all loose candidates (including symbolic targets) for
        // both names before consulting a single packed table.
        internal ReadOnlySpan<Candidate> ReadCandidates(string name, Span<Candidate> candidates)
        {
            ArgumentException.ThrowIfNullOrEmpty(name);
            if (name == "@") name = "HEAD";
            // Only previously validated spellings can occupy a path slot.
            var paths = store.TakePaths(name);
            if (paths == null && !RefName.IsValid(name))
                throw new ArgumentException("Invalid reference name.", nameof(name));
            if (name == "FETCH_HEAD" || name == "ORIG_HEAD" && store._common == null)
            {
                var path = Path.Combine(store._layout.GitDirectory, name);
                var lines = MetadataFile.Read(path, MaxTableBytes);
                if (string.IsNullOrEmpty(lines)) return candidates[..0];
                int end = lines.AsSpan().IndexOfAny('\t', '\r', '\n');
                var key = new RefName(name);
                var id = ParseId(end < 0 ? lines : lines.AsSpan(0, end), store._layout.Format);
                candidates[0] = new(key, key, null, new GitReference(name, id));
                return candidates[..1];
            }
            if (store._common == null && !store._layout.FullVerification && name != "HEAD")
            {
                paths ??= new LookupPaths(name, store._layout);
                var matches = ReadPaths(paths, candidates);
                store.ReturnPaths(paths);
                return matches;
            }

            if (name is "HEAD" or "ORIG_HEAD" || name.StartsWith("refs/", StringComparison.Ordinal))
            {
                var full = new RefName(name);
                candidates[0] = Follow(full, ReadLoose(full));
                return candidates[..1];
            }
            for (int i = 0; i < Prefixes.Length; i++)
            {
                var full = new RefName(Prefixes[i] + name);
                candidates[i] = Follow(full, ReadLoose(full));
            }
            var remoteHead = new RefName(candidates[^2].Name.Value + "/HEAD");
            candidates[^1] = Follow(remoteHead, ReadLoose(remoteHead));
            return candidates;
        }

        // Like Git, probe the complete loose path on each lookup. Parent
        // directories may be symlinks. The ref file itself must not be one.
        private ReadOnlySpan<Candidate> ReadPaths(LookupPaths paths, Span<Candidate> candidates)
        {
            bool directory = false;
            for (int i = 0; i < paths.Loose.Length; i++)
            {
                var file = paths.Loose[i];
                file.Refresh();
                var attributes = Attributes(file);
                directory = (attributes.GetValueOrDefault() & FileAttributes.Directory) != 0;
                var name = paths.Candidates[i];
                string? value = attributes.HasValue && !directory ? MetadataFile.ReadLoose(file, paths.Recent.Text) : null;
                // Reuse a direct ID only for the same spelling and freshly
                // compared bytes. Always follow symbolic targets again.
                if (value != null && ReferenceEquals(value, paths.Recent.Text) && paths.Recent.Direct?.Name == name.Value)
                    candidates[i] = new(name, name, null, paths.Recent.Direct);
                else
                {
                    candidates[i] = Follow(name, value);
                    if (value != null && candidates[i].FirstTarget == null) paths.Recent = (value, candidates[i].Loose);
                }
            }
            // Only a directory at refs/remotes/<name> can contain a loose HEAD.
            if (paths.Candidates.Length > 1)
            {
                var head = paths.Candidates[^1];
                candidates[^1] = Follow(head, directory ? ReadLoose(head) : null);
            }
            return candidates[..paths.Candidates.Length];
        }

        private string? ReadLoose(RefName name)
        {
            if (store._common != null)
                return Packed.GetValueOrDefault(name.Value)?.SymbolicTarget is { } target ? "ref: " + target : null;
            if (_loose is not null)
                return _loose.GetValueOrDefault(name.Value);
            if (store._layout.FullVerification) return ReadLooseChecked(name);
            var path = Path.Join(name.IsPrivate ? store._layout.GitDirectory : store._layout.CommonDirectory, name.Value);
            return ReadFile(path, Attributes(path));
        }

        // Enumeration and updates check the entire path in both modes.
        internal string? ReadLooseChecked(RefName name)
        {
            string path = name.IsPrivate ? store._layout.GitDirectory : store._layout.CommonDirectory;
            FileAttributes? attributes = null;
            foreach (var range in name.Value.AsSpan().Split('/'))
            {
                path = Path.Join(path, name.Value.AsSpan(range));
                attributes = Attributes(path);
                if (attributes is null) return null;
            }
            return ReadFile(path, attributes);
        }

        private static string? ReadFile(string path, FileAttributes? attributes) =>
            attributes is { } flags && (flags & FileAttributes.Directory) == 0
                ? MetadataFile.Read(path)?.TrimEnd('\r', '\n', ' ', '\t') : null;

        private static FileAttributes? Attributes(string path) => Attributes(new FileInfo(path));

        private static FileAttributes? Attributes(FileSystemInfo file)
        {
            var attributes = file.Attributes;
            if (attributes == (FileAttributes)(-1))
                return null;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException("Filesystem links within the reference store are unsupported.");
            return attributes;
        }

        private static void CheckLink(string path)
        {
            if (new FileInfo(path).LinkTarget is not null)
                throw new NotSupportedException("Filesystem links within the reference store are unsupported.");
        }

        internal void AddLooseNames(SortedSet<string> names, string root, bool? perWorktree, bool tagsOnly = false)
        {
            var refs = Path.Combine(root, "refs");
            if (Attributes(refs) is null)
                return;
            if (tagsOnly)
            {
                refs = Path.Combine(refs, "tags");
                if ((Attributes(refs) & FileAttributes.Directory) != FileAttributes.Directory) return;
            }
            var pending = new Stack<string>();
            pending.Push(refs);
            while (pending.TryPop(out var dir))
            {
                IEnumerable<string> entries;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(dir);
                }
                catch (DirectoryNotFoundException)
                {
                    // A concurrent pack-refs can remove empty subdirectories.
                    continue;
                }
                foreach (var path in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (Path.GetFileName(path).StartsWith('.') || path.EndsWith(".lock", StringComparison.Ordinal))
                        continue;
                    if (Attributes(path) is not { } attributes)
                        continue;
                    var name = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (perWorktree is null || new RefName(name + "/").IsPrivate == perWorktree)
                            pending.Push(path);
                        continue;
                    }
                    if (RefName.FromStorage(name).IsPrivate == perWorktree || perWorktree is null)
                        names.Add(name);
                }
            }
        }

        private Dictionary<string, GitReference> ReadPacked()
        {
            if (store._common != null)
                return Combine(store._common.References(token), store._private?.References(token));
            var path = store._packedPath;
            return HasTable(path, store._table.HasSnapshot) ? store._table.Read(path, store._layout.Format, token) : [];
        }

        internal static bool HasTable(string path, bool cached)
        {
            // On Linux readlink checks for a link without querying the file's
            // permissions. The open handles a concurrently removed table.
            if (!OperatingSystem.IsLinux() || !cached) return Attributes(path) is not null;
            CheckLink(path);
            return true;
        }
    }
}
