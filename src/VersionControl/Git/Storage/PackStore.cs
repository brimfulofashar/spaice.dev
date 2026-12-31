using System.Buffers;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Runtime.Intrinsics.X86;
using Microsoft.Win32.SafeHandles;

namespace VersionControl.Git;

internal sealed partial class PackStore(string objectsDirectory, GitObjectFormat format, PackIndexCache? cache = null,
    bool fullVerification = true)
{
    internal const long CacheLimit = 256L * 1024 * 1024;
    private const int MaxChainLength = 4096;
    private const int MaxSpillToCache = 8 * Scratch.MemoryLimit;
    private readonly string _directory = Path.Combine(objectsDirectory, "pack");
    private readonly PackIndexCache _indexes = cache ?? new(CacheLimit);
    internal PackIndexCache Indexes => _indexes;
    private readonly Lock _loadIndex = new();
    private sealed record Snapshot(PackIndex Index, byte[] Contents);
    private volatile Snapshot? _snapshot;
    private sealed record DeltaRange(ObjectId Id, WeakReference<PackIndex> Index, long Length,
        long Start, int Size, GitObjectKind Kind, byte[]? Encoded = null, byte[]? Payload = null, long SpillLength = 0);
    private volatile DeltaRange? _delta;
    private RawBlobs? _raw;
    private sealed record PackScan(DateTime Modified, long Expires);
    private volatile PackScan? _scan;

    // Avoid copying every object on a one-way scan. A fingerprint is only
    // an admission hint. A hit requires both the full ID and the exact
    // bytes of the freshly read pack entry, including its type and size.
    private sealed class RawBlobs
    {
        private sealed record Copy(byte[] Encoded, byte[] Payload);
        private readonly MetadataCache<ObjectId, Copy> _verified = new(1024 * 1024, ObjectId.DigestComparer.Instance);
        private readonly int[] _recent = new int[512];

        internal GitObject Read(PackReader pack, Entry entry, ReadOnlySpan<byte> encoded, CancellationToken token)
        {
            if (_verified.Find(entry.Id) is { } copy && encoded.SequenceEqual(copy.Encoded))
                return GitObject.CopyVerified(entry.Id, GitObjectKind.Blob, copy.Payload);

            var result = Extract(pack, entry, GitObjectKind.Blob, null, token);
            int hash = ObjectId.DigestComparer.Instance.GetHashCode(entry.Id);
            if (Interlocked.Exchange(ref _recent[hash & (_recent.Length - 1)], hash) == hash &&
                result.Content is MemoryStream content)
                _verified.Remember(entry.Id, new Copy(encoded.ToArray(), content.ToArray()),
                    encoded.Length + (int)result.Length + 192);
            return result;
        }
    }

    internal void ForgetPack(string indexPath)
    {
        _indexes.Forget(indexPath);
        _snapshot = null;
        _delta = null;
        _raw = null;
        _scan = null;
    }

    internal GitObject? TryRead(ObjectId id, CancellationToken cancellationToken, LooseStore? loose = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (fullVerification && loose != null)
        {
            if (loose.TryRead(id, cancellationToken) is { } current) return current;
            loose = null;
        }
        // Prefer a known packed copy. A stale hint must not hide an
        // object that has since been unpacked or moved to another pack.
        var (candidate, known, offset) = _indexes.Candidate(id, cancellationToken);
        if (candidate == null && loose?.TryRead(id, cancellationToken) is { } value) return value;
        try
        {
            if (!fullVerification && known is { MembershipOnly: false })
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var file = OpenCurrent(candidate!, known);
                if (file != null)
                {
                    using var pack = new PackReader(file, RandomAccess.GetLength(file));
                    known.ValidatePack(pack);
                    return ReadRaw(known, pack, offset, id, cancellationToken);
                }
            }
            foreach (var found in OpenPacks(id, cancellationToken, candidate))
                return ReadRaw(found.Index, found.Pack, found.Offset, id, cancellationToken);
        }
        catch (EndOfStreamException error)
        {
            throw new InvalidDataException("Truncated pack entry.", error);
        }
        return candidate == null ? null : loose?.TryRead(id, cancellationToken);
    }

    private GitObject ReadRaw(PackIndex index, PackReader pack, long offset, ObjectId id, CancellationToken token)
    {
        if (_delta is { } range && range.Id == id && range.Length == pack.Length &&
            range.Index.TryGetTarget(out var prior) && prior == index)
        {
            if (range.Encoded is null)
                return Capture(range, index, pack, offset, token);
            if (pack.Matches(range.Start, range.Encoded, token))
            {
                if (range.SpillLength == 0) return GitObject.CopyVerified(id, range.Kind, range.Payload!);
                using var data = new MemoryStream(range.Payload!, writable: false);
                using var decoded = new BrotliStream(data, CompressionMode.Decompress);
                return GitObject.ReadVerified(id, range.Kind, range.SpillLength, decoded, token);
            }
        }
        return Read(index, pack, offset, token, standalone: true);
    }

    // On the second raw read, verify the entire chain from the exact bytes
    // that will be compared on later reads. The range includes every entry
    // header, delta program and base. Never retain the caller's own buffer.
    private GitObject Capture(DeltaRange range, PackIndex index, PackReader pack, long offset, CancellationToken token)
    {
        byte[] bytes = GC.AllocateUninitializedArray<byte>(range.Size);
        pack.Position = range.Start;
        pack.ReadExactly(bytes);
        using var view = new PackReader(bytes, range.Start, pack.Length);
        GitObject result;
        try { result = Read(index, view, offset, token); }
        catch (EndOfStreamException)
        {
            // A changed delta can refer to an object outside the old range.
            return Read(index, pack, offset, token, standalone: true);
        }
        try
        {
            if (result.Kind == range.Kind)
            {
                if (result.Content is MemoryStream stream)
                    _delta = range with { Encoded = bytes, Payload = stream.ToArray() };
                else if (result.Length <= MaxSpillToCache && Compress(result.Content, token) is { } compressed)
                    _delta = range with { Encoded = bytes, Payload = compressed, SpillLength = result.Length };
                else
                    _delta = null;
            }
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    // Large results still need a private file per caller. Cache a compact
    // copy only if it fits the same budget as a small decoded result.
    private static byte[]? Compress(Stream input, CancellationToken token)
    {
        byte[] source = ArrayPool<byte>.Shared.Rent(65536);
        byte[] output = ArrayPool<byte>.Shared.Rent(Scratch.MemoryLimit);
        try
        {
            using var encoder = new BrotliEncoder(quality: 0, window: 18);
            int size = 0;
            do
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(source);
                if (read == 0) return null;
                bool final = input.Position == input.Length;
                var status = encoder.Compress(source.AsSpan(0, read), output.AsSpan(size, Scratch.MemoryLimit - size),
                    out int consumed, out int written, final);
                if (status != OperationStatus.Done || consumed != read) return null;
                size += written;
            } while (input.Position != input.Length);
            return output[..size];
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(source);
            ArrayPool<byte>.Shared.Return(output);
            input.Position = 0;
        }
    }

    internal sealed record TreeBase(byte[] Bytes, int Depth);

    internal enum IndexLookup { Full, Probe, ProbeLarge }

    // One operation owns the enumerator, and thus the open pack, until it
    // switches packs or finishes. Never share stream positions across readers.
    internal sealed class Cursor(PackStore store, IndexLookup lookup = IndexLookup.Full,
        MetadataCache<ObjectId, TreeBase>? treeBases = null) : IDisposable
    {
        // Only ordinary tree comparisons share intermediate tree versions.
        // Object reads, transfers and full verification never use this cache.
        internal bool ComparingTrees => treeBases != null;
        private Probe? _probe;
        private IEnumerator<(PackIndex Index, PackReader Pack, long Offset)>? _active;
        internal PackIndex? ActiveIndex => _active?.Current.Index;
        private Dictionary<ObjectId, (GitObjectKind Kind, byte[] Bytes, int Depth)>? _bases;
        private int _baseCost;

        // An intermediate base can become a requested object on a later
        // read. Verify its ID before returning it to the caller.
        internal GitObject? FindBase(ObjectId id, int pending, out int depth)
        {
            depth = 0;
            (GitObjectKind Kind, byte[] Bytes, int Depth) saved;
            if (treeBases?.Find(id) is { } tree) saved = (GitObjectKind.Tree, tree.Bytes, tree.Depth);
            else if (_bases is null || !_bases.TryGetValue(id, out saved)) return null;
            depth = saved.Depth;
            if (pending + depth >= MaxChainLength)
                throw new NotSupportedException("Pack delta chain exceeds 4096 objects.");
            if (pending == 0 && !ComparingTrees) return GitObject.VerifyBuffer(id, saved.Kind, saved.Bytes.ToArray());
            return GitObject.Buffered(id, saved.Kind, saved.Bytes);
        }

        internal void RememberBase(GitObject basis, int depth)
        {
            if (basis.Length > GitObject.BufferedLimit || basis.Content is not MemoryStream bytes) return;
            int cost = (int)basis.Length + 256;
            // Each comparison opens its own cursor. Share tree bases so
            // adjacent comparisons can also stop partway through a chain.
            if (treeBases != null && basis.Kind == GitObjectKind.Tree)
            {
                treeBases.Remember(basis.Id, new(bytes.ToArray(), depth), cost);
                return;
            }
            _bases ??= new(ObjectId.DigestComparer.Instance);
            if (_bases.ContainsKey(basis.Id)) return;
            if (_baseCost + cost > 32 * 1024 * 1024)
            {
                _bases.Clear();
                _baseCost = 0;
            }
            _bases.Add(basis.Id, (basis.Kind, bytes.ToArray(), depth));
            _baseCost += cost;
        }

        // A range only needs the parents of excluded commits. Decode small
        // whole entries into caller-owned scratch without allocating a payload.
        // Leave deltas and large entries to the full reader.
        internal bool TryReadAncestry(ObjectId id, Span<byte> scratch,
            PackIndex? known, int ordinal, int rank, out int lengthRead)
        {
            lengthRead = 0;
            if (_active == null) return false;
            var (index, pack, _) = _active.Current;
            if (index.MembershipOnly || index == known && ordinal < 0) return false;
            long offset = index != known ? index.FindOffset(id)
                : rank >= 0 ? index.StartAt(rank) : index.Offset(ordinal);
            if (offset < 0) return false;
            try
            {
                long end = index == known && rank >= 0
                    ? index.EndAt(rank, pack.Length)
                    : index.GetEntry(offset, pack.Length).End;
                // Most whole commits have a two-byte size header. When the
                // complete entry is buffered, decode it without a stream seek.
                var entry = pack.BufferedEntry(offset, end);
                long length;
                ReadOnlySpan<byte> compressed;
                if (entry.Length is >= 3 and <= 16384 && (entry[0] & 0xf0) == 0x90 && entry[1] < 128)
                {
                    length = (entry[0] & 15) | (entry[1] << 4);
                    compressed = entry[2..];
                }
                else
                {
                    pack.SeekCommit(offset, end);
                    int first = ReadByte(pack);
                    if (((first >> 4) & 7) != (int)GitObjectKind.Commit) return false;
                    length = ReadLength(pack, first);
                    long n = end - pack.Position;
                    if (n is <= 0 or > 16384) return false;
                    compressed = pack.Peek((int)n);
                }
                if (length >= scratch.Length) return false;
                var bytes = scratch[..(int)length];
                if (!SmallInflater.TryDecode(compressed, bytes))
                {
                    pack.Position = end - compressed.Length;
                    using var source = new ZlibSource(pack, compressed.Length);
                    using var stream = new ZLibStream(source, CompressionMode.Decompress);
                    // Probe one byte past the declared length to check the
                    // complete stream, including its checksum and end.
                    int limit = bytes.Length + 1;
                    if (stream.ReadAtLeast(scratch[..limit], limit, throwOnEndOfStream: false) != bytes.Length)
                        throw new InvalidDataException("Incorrect packed commit length.");
                    source.EnsureConsumed();
                }
                lengthRead = bytes.Length;
                return true;
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("Truncated pack entry.", error);
            }
        }

        internal GitObject? TryReadActiveOrCached(ObjectId id, CancellationToken token, bool allowSnapshot = true)
        {
            if (_probe != null)
            {
                if (_probe.TryRead(id, this, token) is { } obj) return obj;
                ClosePack();
            }
            if (_active is not null && !_active.Current.Index.MembershipOnly)
            {
                long offset = _active.Current.Index.FindOffset(id);
                if (offset >= 0) return Read(offset, token, reuseBases: true);
            }
            if (allowSnapshot && store._snapshot is { } snapshot)
            {
                long offset = snapshot.Index.FindOffset(id);
                if (offset >= 0)
                {
                    using var reader = new PackReader(snapshot.Contents);
                    return Read(snapshot.Index, reader, offset, token);
                }
            }
            return null;
        }

        internal GitObject? TryRead(ObjectId id, CancellationToken token, bool retainSnapshot = true)
        {
            ClosePack();
            if (lookup != IndexLookup.Full)
            {
                _probe = store.TryProbe(id, lookup, token);
                lookup = IndexLookup.Full;
                if (_probe?.TryRead(id, this, token) is { } obj) return obj;
                ClosePack();
            }
            return Locate(id, token, retainSnapshot) ? Read(_active!.Current.Offset, token) : null;
        }

        internal bool Contains(ObjectId id, CancellationToken token, LooseStore loose)
        {
            token.ThrowIfCancellationRequested();
            if (_active != null && _active.Current.Index.FindOffset(id) is >= 0 and var offset)
            {
                if (offset >= _active.Current.Pack.Length - id.Format.ByteLength())
                    throw new InvalidDataException("Pack offset outside object data.");
                return true;
            }
            ClosePack();
            return Locate(id, token, retainSnapshot: false, membershipOnly: true) || loose.Contains(id);
        }

        private bool Locate(ObjectId id, CancellationToken token, bool retainSnapshot, bool membershipOnly = false)
        {
            _active = store.OpenPacks(id, token, store._indexes.Candidate(id, token).Path, retainSnapshot, membershipOnly).GetEnumerator();
            if (_active.MoveNext()) return true;
            ClosePack();
            return false;
        }

        private GitObject Read(long offset, CancellationToken token, bool reuseBases = false)
        {
            var (index, pack, _) = _active!.Current;
            return Read(index, pack, offset, token, reuseBases);
        }

        private GitObject Read(PackIndex index, PackReader pack, long offset, CancellationToken token, bool reuseBases = false)
        {
            try
            {
                return store.Read(index, pack, offset, token, traversal: reuseBases || treeBases != null ? this : null);
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("Truncated pack entry.", error);
            }
        }

        public void Dispose() => ClosePack();

        private void ClosePack()
        {
            _probe?.Dispose();
            _probe = null;
            _active?.Dispose();
            _active = null;
            _bases = null;
            _baseCost = 0;
        }
    }

    internal IEnumerable<ObjectId> Find(string lowercaseHexPrefix, CancellationToken cancellationToken)
    {
        foreach (var (index, _, _) in OpenPacks(null, cancellationToken, null))
            foreach (var id in index.Find(lowercaseHexPrefix, cancellationToken))
                yield return id;
    }

    // Claim each requested ID once, leaving only loose objects to the caller.
    internal void CopySelection(HashSet<ObjectId> remaining, IncomingPack output, CancellationToken token)
    {
        if (remaining.Count == 0) return;
        if (remaining.Count > PackWriter.MaxMembers) throw new NotSupportedException("Too many objects in one pack.");
        foreach (var (index, pack, _) in OpenPacks(null, token, null))
        {
            var positions = new long[Math.Min(remaining.Count, index.Count)];
            // Search the smaller set. Removing an ID while enumerating a
            // HashSet leaves the remaining entries in place.
            var candidates = index.Count < remaining.Count ? index.Find("", token).Where(remaining.Contains) : remaining;
            int count = 0;
            foreach (var id in candidates)
            {
                token.ThrowIfCancellationRequested();
                long offset = index.FindOffset(id);
                if (offset < 0) continue;
                positions[count++] = offset;
                remaining.Remove(id);
            }
            if (count == 0) continue;
            Array.Resize(ref positions, count);
            Array.Sort(positions);
            // Keep reference deltas only when their base was chosen from
            // this pack. Mixing duplicate representations can create cycles.
            output.ImportIndexed(pack, index, positions,
                id => Array.BinarySearch(positions, index.FindOffset(id)) >= 0,
                id => Read(index, pack, index.FindOffset(id), token), token);
            if (remaining.Count == 0) return;
        }
    }

    // Always enumerate on a miss, including a stale suggestion. Retry a
    // race with an unlink once and retain the handle through extraction.
    private IEnumerable<(PackIndex Index, PackReader Pack, long Offset)> OpenPacks(
        ObjectId? id, CancellationToken token, string? candidate, bool retainSnapshot = false, bool membershipOnly = false)
    {
        token.ThrowIfCancellationRequested();
        membershipOnly &= !fullVerification;
        for (int attempt = candidate is null ? 0 : -1; attempt < 2; attempt++)
        {
            IEnumerable<string> paths;
            PackScan? refresh = null;
            bool reuse = false;
            if (attempt >= 0 && !fullVerification && !retainSnapshot && id.HasValue && OperatingSystem.IsLinux())
            {
                long now = Environment.TickCount64;
                DateTime modified = Directory.GetLastWriteTimeUtc(_directory);
                // Age the directory past coarse timestamp boundaries before
                // trusting a complete negative scan for up to one second.
                if (modified.Ticks % TimeSpan.TicksPerSecond != 0 && modified < DateTime.UtcNow.AddSeconds(-1))
                {
                    if (_scan is { } scan && scan.Modified == modified && now < scan.Expires) reuse = true;
                    else refresh = new PackScan(modified, now + 1000);
                }
            }
            try
            {
                paths = attempt < 0 ? [candidate!] :
                    OperatingSystem.IsLinux() && id.HasValue ? SearchPaths(id.Value, token, reuse) :
                    Directory.EnumerateFiles(_directory, "pack-*.idx");
            }
            catch (DirectoryNotFoundException)
            {
                yield break;
            }
            bool missing = false;
            if (retainSnapshot && attempt >= 0 && id.HasValue) paths = PreferSmallPack(paths);
            foreach (string path in paths)
            {
                token.ThrowIfCancellationRequested();
                if (!OperatingSystem.IsLinux() && attempt >= 0 && id.HasValue && KnownMiss(path, id.Value))
                    continue;
                var index = attempt < 0 && !fullVerification && !retainSnapshot ? CurrentIndex(path) : null;
                if (index == null || index.MembershipOnly && !membershipOnly)
                    index = GetIndex(path, token, membershipOnly);
                if (index == null)
                {
                    _indexes.Forget(path);
                    missing = true;
                    continue;
                }
                long offset = id.HasValue ? index.FindOffset(id.Value) : 0;
                if (offset < 0) continue;

                using var file = TryOpen(Path.ChangeExtension(path, ".pack"));
                if (file == null)
                {
                    _indexes.Forget(path);
                    missing = true;
                    continue;
                }
                long size = RandomAccess.GetLength(file);
                byte[]? snapshot = retainSnapshot && size <= PackReader.SnapshotLimit ? new byte[(int)size] : null;
                using var pack = snapshot is null ? new PackReader(file, size) : new PackReader(snapshot);
                try
                {
                    if (snapshot is not null) file.ReadExactly(snapshot, 0);
                    index.ValidatePack(pack);
                    if (index.MembershipOnly && offset >= size - format.ByteLength())
                        throw new InvalidDataException("Pack offset outside object data.");
                }
                catch (EndOfStreamException error)
                {
                    throw new InvalidDataException("Truncated pack.", error);
                }
                if (attempt >= 0 && id.HasValue) _indexes.RememberLocation(id.Value, path);
                // Only retain one small pack. Independent raw reads always
                // reopen the storage files. Each extracted object is verified.
                if (snapshot is not null && index.Size <= 256 * 1024 && id.HasValue && index.Matches(snapshot))
                    _snapshot = new Snapshot(index, snapshot);
                yield return (index, pack, offset);
            }
            if (attempt >= 0 && !missing)
            {
                if (refresh != null) _scan = refresh;
                yield break;
            }
        }
    }

    // A small newly published pack often contains both tips. Before
    // building a cold index, look ahead by just one candidate. Prefer
    // the cheaper index and keep the original candidate for a miss.
    private static IEnumerable<string> PreferSmallPack(IEnumerable<string> paths)
    {
        using var e = paths.GetEnumerator();
        if (!e.MoveNext()) yield break;
        string first = e.Current;
        if (!e.MoveNext())
        {
            yield return first;
            yield break;
        }
        string second = e.Current;
        var a = new FileInfo(first);
        var b = new FileInfo(second);
        if (a.Exists && b.Exists && a.Length > b.Length) (first, second) = (second, first);
        yield return first;
        yield return second;
        while (e.MoveNext()) yield return e.Current;
    }

    // Enumerate the live directory even on a repeated miss. An unchanged
    // validated index can exclude a pack using the same metadata checks as
    // GetIndex. A possible hit in the scan still opens the index.
    private IEnumerable<string> SearchPaths(ObjectId id, CancellationToken token, bool reuse)
    {
        // Linux uses case-sensitive names. Check the directory entry
        // directly, without allocating a path and FileInfo for each miss.
        return new FileSystemEnumerable<string>(_directory, static (ref FileSystemEntry entry) => entry.ToFullPath(),
            new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
            {
                var name = entry.FileName;
                if (!name.StartsWith("pack-") || !name.EndsWith(".idx") || entry.IsDirectory) return false;
                token.ThrowIfCancellationRequested();
                Span<char> path = stackalloc char[512];
                if (!Path.TryJoin(entry.Directory, name, path, out int length)) return true;
                var cached = _indexes.Find(path[..length]);
                if (cached == null || cached.FindOffset(id) >= 0) return true;
                // Always enumerate, including when many publications share a timestamp.
                // Only skip stat on a negative hit in a known content-addressed pack.
                if (reuse && cached.MatchesName(name)) return false;
                return entry.Length != cached.IndexLength || entry.LastWriteTimeUtc.UtcDateTime != cached.LastWriteTimeUtc;
            }
        };
    }

    private bool KnownMiss(string path, ObjectId id)
    {
        var cached = _indexes.Find(path);
        if (cached is null || cached.FindOffset(id) >= 0) return false;
        var file = new FileInfo(path);
        return file.Exists && file.Length == cached.IndexLength && file.LastWriteTimeUtc == cached.LastWriteTimeUtc;
    }

    private static SafeFileHandle? TryOpen(string path)
    {
        try
        {
            return RepositoryFile.OpenRead(path);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool Current(FileInfo file, PackIndex index) =>
        file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
        index.IndexLength == file.Length && index.LastWriteTimeUtc == file.LastWriteTimeUtc;

    private PackIndex? CurrentIndex(string path)
    {
        var cached = _indexes.Find(path);
        return cached != null && Current(new FileInfo(path), cached) ? cached : null;
    }

    // Only retain paths. Never hold an index past eviction or share
    // mutable FileInfo state between simultaneous reads.
    private sealed class PackPaths(string path)
    {
        internal readonly string Name = path;
        internal readonly FileInfo Index = new(path);
        internal readonly string Pack = Path.ChangeExtension(path, ".pack");
    }

    private PackPaths?[]? _paths;

    private SafeFileHandle? OpenCurrent(string path, PackIndex index)
    {
        var entries = _paths ??= new PackPaths?[64];
        ref var slot = ref entries[index.GetHashCode() & 63];
        var paths = Interlocked.Exchange(ref slot, null);
        if (paths == null || paths.Name != path) paths = new PackPaths(path);
        paths.Index.Refresh();
        bool current = Current(paths.Index, index);
        Volatile.Write(ref slot, paths);
        return current ? TryOpen(paths.Pack) : null;
    }

    private PackIndex? GetIndex(string path, CancellationToken token, bool membershipOnly)
    {
        using var file = TryOpen(path);
        if (file == null) return null;
        token.ThrowIfCancellationRequested();
        bool Usable(PackIndex index) => (membershipOnly || !index.MembershipOnly) &&
            index.IndexLength == RandomAccess.GetLength(file) && index.LastWriteTimeUtc == File.GetLastWriteTimeUtc(file);

        var cached = _indexes.Find(path);
        if (cached != null && Usable(cached)) return cached;

        // Serialize large allocations without making cache hits wait for disk
        // reads or checksum validation. A competing load may have just finished.
        lock (_loadIndex)
        {
            token.ThrowIfCancellationRequested();
            var current = _indexes.Find(path);
            if (current != null && current != cached && Usable(current)) return current;

            PackIndex index;
            try
            {
                var mode = fullVerification ? PackIndexMode.Verify :
                    membershipOnly ? PackIndexMode.Membership : PackIndexMode.Read;
                index = new PackIndex(file, format, CacheLimit, token, mode);
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("Truncated pack index.", error);
            }
            _indexes.Remember(path, index);
            return index;
        }
    }

    private readonly record struct Entry(ObjectId Id, long Start, long End, long Length);

    private GitObject Read(PackIndex index, PackReader pack, long offset, CancellationToken token,
        bool standalone = false, Cursor? traversal = null)
    {
        bool comparing = traversal?.ComparingTrees == true;
        EntryRole Role(bool isBase)
        {
            if (isBase) return fullVerification ? EntryRole.VerifiedBase : EntryRole.Unverified;
            return comparing ? EntryRole.Unverified : EntryRole.Result;
        }

        long start = offset, limit = offset;
        int depth = 0;
        HashSet<long>? seen = null;
        Stack<Entry>? deltas = null;
        Span<byte> reference = stackalloc byte[format.ByteLength()];
        GitObject current;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var (id, end) = index.GetEntry(offset, pack.Length);
            if (traversal?.FindBase(id, deltas?.Count ?? 0, out depth) is { } saved)
            {
                if (deltas is null) return saved;
                current = saved;
                break;
            }
            start = Math.Min(start, offset);
            limit = Math.Max(limit, end);
            pack.Position = offset;
            if (standalone && deltas is null) pack.PrefetchEntry(end - offset);
            int first = ReadByte(pack);
            int type = (first >> 4) & 7;
            long length = ReadLength(pack, first);
            if (type is >= 1 and <= 4)
            {
                var entry = new Entry(id, pack.Position, end, length);
                if (standalone && deltas is null && type == (int)GitObjectKind.Blob &&
                    length <= GitObject.BufferedLimit && pack.BufferedEntry(offset, end) is { IsEmpty: false } encoded)
                    return LazyInitializer.EnsureInitialized(ref _raw).Read(pack, entry, encoded, token);
                current = Extract(pack, entry, (GitObjectKind)type, null, token, Role(deltas is not null));
                if (deltas is null) return current;
                break;
            }

            if (!(seen ??= []).Add(offset)) throw new InvalidDataException("Cyclic pack delta.");
            if (seen.Count >= MaxChainLength)
                throw new NotSupportedException("Pack delta chain exceeds 4096 objects.");
            if (type == 6)
                offset -= ReadDistance(pack);
            else if (type == 7)
            {
                pack.ReadExactly(reference);
                offset = index.FindOffset(new ObjectId(reference));
            }
            else throw new InvalidDataException("Unknown packed object type.");

            (deltas ??= new Stack<Entry>()).Push(new Entry(id, pack.Position, end, length));
        }

        // A chain of small blobs can fill one or more SHA-1 batches.
        // Only use a batch when at least three quarters of its lanes
        // could be filled. Larger versions resume on the streaming path.
        int pending = deltas.Count;
        // A traversal can reuse intermediate bases across many related files.
        if (fullVerification && traversal == null && pending >= 12 && current.Kind == GitObjectKind.Blob &&
            current.Length <= Sha1Batch.BlobLimit && format == GitObjectFormat.Sha1 &&
            Avx2.IsSupported && Ssse3.IsSupported && current.Content is MemoryStream content &&
            ReadSmallBlobs(pack, deltas, content, token) is { } blob)
        {
            current.Dispose();
            current = blob;
            depth += pending - deltas.Count;
        }

        // Streaming reconstruction alternates two scratch buffers.
        using var verifier = deltas.Count > 1 ? new GitObject.DeltaVerifier(current.Kind, format) : null;
        while (deltas.TryPop(out var entry))
        {
            using var basis = current;
            token.ThrowIfCancellationRequested();
            // Keep the immediate predecessor and every fourth version behind it.
            // Copying every tree crowds out other chains in the shared cache.
            if (!comparing || deltas.Count % 4 == 0) traversal?.RememberBase(basis, depth);
            depth++;
            // The final tree must own its bytes even if no hash is required.
            current = Extract(pack, entry, basis.Kind, basis.Content, token, Role(deltas.Count != 0),
                deltas.Count == 0 && comparing ? null : verifier);
        }
        if (standalone && current.Length <= MaxSpillToCache && limit - start <= Scratch.MemoryLimit)
        {
            _delta = new DeltaRange(current.Id, new(index), pack.Length, start, (int)(limit - start), current.Kind);
        }
        return current;
    }

    private static GitObject? ReadSmallBlobs(PackReader pack, Stack<Entry> deltas, MemoryStream basis,
        CancellationToken token)
    {
        var hashes = new Sha1Batch();
        byte[] program = GC.AllocateUninitializedArray<byte>(512);
        using var instructions = new MemoryStream(program);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Sha1Batch.BlobBufferBytes);
        try
        {
            MemoryStream input = basis;
            ArraySegment<byte> payload = default;
            ObjectId id = default;
            // Consume only the small deltas. A partial batch must also
            // pass verification before streaming can use the last version.
            while (deltas.TryPeek(out var entry))
            {
                token.ThrowIfCancellationRequested();
                long size = entry.End - entry.Start;
                if (size <= 0 || size > 1024 || entry.Length > program.Length) break;
                pack.Position = entry.Start;
                var encoded = pack.Peek((int)size);
                if (!SmallInflater.CanDecode(encoded)) break;
                instructions.Position = 0;
                instructions.SetLength(entry.Length);
                if (!SmallInflater.TryDecode(encoded, program.AsSpan(0, (int)entry.Length))) break;
                using var delta = new PackDeltaStream(input, instructions, entry.Length, token);
                if (delta.Length > Sha1Batch.BlobLimit) break;
                id = entry.Id;
                payload = hashes.AddBlob(id, delta, buffer);
                deltas.Pop();
                if (deltas.Count == 0) break;
                input = new MemoryStream(buffer, payload.Offset, payload.Count, writable: false);
            }
            if (payload.Array is null) return null;
            hashes.Flush(buffer.AsSpan(0, Sha1Batch.BlobBufferBytes));
            return GitObject.CopyVerified(id, GitObjectKind.Blob, payload.AsSpan());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private enum EntryRole { Result, Unverified, VerifiedBase }

    private static GitObject Extract(PackReader pack, Entry entry, GitObjectKind kind, Stream? basis,
        CancellationToken token, EntryRole role = EntryRole.Result, GitObject.DeltaVerifier? verifier = null)
    {
        long size = entry.End - entry.Start;
        if (size <= 0) throw new InvalidDataException("Missing packed object data.");
        pack.Position = entry.Start;
        if (size <= 16384 && entry.Length <= GitObject.BufferedLimit)
        {
            var compressed = pack.Peek((int)size);
            if (SmallInflater.CanDecode(compressed))
            {
                var bytes = GC.AllocateUninitializedArray<byte>((int)entry.Length);
                if (SmallInflater.TryDecode(compressed, bytes))
                {
                    if (basis is null) return role == EntryRole.Unverified ? GitObject.Buffered(entry.Id, kind, bytes)
                        : GitObject.VerifyBuffer(entry.Id, kind, bytes);
                    using var instructions = new MemoryStream(bytes, writable: false);
                    using var delta = new PackDeltaStream(basis, instructions, entry.Length, token);
                    return ReadDelta(delta);
                }
            }
        }

        using var source = new ZlibSource(pack, size);
        using var inflated = new ZLibStream(source, CompressionMode.Decompress);
        using var program = basis is null ? null : new PackDeltaStream(basis, inflated, entry.Length, token);
        var result = program is not null ? ReadDelta(program)
            : role == EntryRole.Unverified ? GitObject.ReadUnverified(entry.Id, kind, entry.Length, inflated, token, null)
            : GitObject.ReadVerified(entry.Id, kind, entry.Length, inflated, token);
        try
        {
            source.EnsureConsumed();
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }

        GitObject ReadDelta(PackDeltaStream delta)
        {
            if (role == EntryRole.Unverified) return GitObject.ReadUnverified(entry.Id, kind, delta.Length, delta, token, verifier);
            if (verifier is not null && basis is MemoryStream memory && delta.Length <= Scratch.MemoryLimit)
                return verifier.Read(entry.Id, memory, delta, role == EntryRole.VerifiedBase);
            return GitObject.ReadVerified(entry.Id, kind, delta.Length, delta, token, role == EntryRole.VerifiedBase ? verifier : null);
        }
    }

    private static int ReadByte(Stream input)
    {
        int value = input.ReadByte();
        return value < 0 ? throw new InvalidDataException("Truncated pack entry header.") : value;
    }

    internal static long ReadLength(Stream pack, int value)
    {
        long size = value & 15;
        for (int shift = 4; value >= 128; shift += 7)
        {
            value = ReadByte(pack);
            if (shift >= 63 || (value & 127) > (long.MaxValue >> shift))
                throw new InvalidDataException("Packed object size overflow.");
            size |= (long)(value & 127) << shift;
        }
        return size;
    }

    // Each continuation adds one before shifting, unlike the little-endian sizes.
    internal static long ReadDistance(Stream pack)
    {
        int value = ReadByte(pack);
        long distance = value & 127;
        while (value >= 128)
        {
            value = ReadByte(pack);
            if (distance >= long.MaxValue >> 7)
                throw new InvalidDataException("Delta offset overflow.");
            distance = ((distance + 1) << 7) | (uint)(value & 127);
        }
        return distance;
    }
}
