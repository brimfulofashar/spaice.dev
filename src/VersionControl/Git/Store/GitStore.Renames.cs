namespace VersionControl.Git;

/// <summary>Rename detection could not complete within its limits.</summary>
internal sealed class GitRenameLimitException(string limit) : InvalidOperationException($"Rename detection exceeded {limit}.")
{
}

internal sealed partial class GitStore
{
    private IEnumerable<GitChange> DetectRenames(IEnumerable<GitChange> changes, CancellationToken token)
    {
        var matcher = new RenameMatcher(this, token);
        foreach (var change in changes) matcher.Add(change);
        matcher.MatchExact();
        matcher.MatchEdited();
        foreach (var change in matcher.Changes)
        {
            token.ThrowIfCancellationRequested();
            if (change is not null) yield return change;
        }
    }

    private sealed class RenameMatcher(GitStore repo, CancellationToken token)
    {
        // Original path order is preserved by replacing additions in place.
        // Each source and destination can be consumed at most once.
        internal readonly List<GitChange?> Changes = [];
        /// <summary>The least percentage of shared content.</summary>
        private const int Similar = 50;
        private const int MaxPairs = 100_000, MaxBlobs = 2_000;
        /// <summary>For buffered paths, matching tables and content signatures, without what the readers keep.</summary>
        private const long MaxMemory = 64L << 20;
        private long _remaining = MaxMemory;

        private void Charge(long bytes)
        {
            if (bytes > _remaining) throw new GitRenameLimitException(nameof(MaxMemory));
            _remaining -= bytes;
        }

        internal void Add(GitChange change)
        {
            // Include space for list growth, both exact indexes, candidate queues,
            // the replacement record and the detached path shared by both sides.
            Charge(1024L + change.Path.Bytes.Length);
            Changes.Add(change);
        }

        private static GitFileMode Category(GitTreeEntry entry) =>
            entry.Mode == GitFileMode.Executable ? GitFileMode.Regular : entry.Mode;

        internal void MatchExact()
        {
            // Index each source twice. Prefer an unchanged basename, then the
            // earliest available source, without scanning large duplicate groups.
            var sources = new Dictionary<(ObjectId, GitFileMode, GitPath), Queue<int>>();
            for (int i = 0; i < Changes.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Changes[i] is not { Kind: GitChangeKind.Deleted, Before: { } entry }) continue;
                Enqueue(entry, entry.Path.FileName, i);
                Enqueue(entry, default, i);
            }
            if (sources.Count == 0) return;
            for (int i = 0; i < Changes.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Changes[i] is not { Kind: GitChangeKind.Added, After: { } entry }) continue;
                var source = Take(entry, entry.Path.FileName) ?? Take(entry, default);
                if (source.HasValue) Pair(source.Value, i, 100);
            }

            void Enqueue(GitTreeEntry entry, GitPath name, int index)
            {
                var key = (entry.Id, Category(entry), name);
                if (!sources.TryGetValue(key, out var queue))
                    sources.Add(key, queue = new Queue<int>());
                queue.Enqueue(index);
            }

            int? Take(GitTreeEntry entry, GitPath name)
            {
                if (sources.TryGetValue((entry.Id, Category(entry), name), out var queue))
                    while (queue.TryDequeue(out int index))
                    {
                        token.ThrowIfCancellationRequested();
                        if (Changes[index] is not null) return index;
                    }
                return null;
            }
        }

        private void Pair(int from, int to, int score)
        {
            Changes[to] = new GitChange(Changes[from]!.Before!.Value, Changes[to]!.After!.Value, score);
            Changes[from] = null;
        }

        internal void MatchEdited()
        {
            var removed = new List<int>();
            var added = new List<int>();
            for (int i = 0; i < Changes.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Changes[i] is { Kind: GitChangeKind.Deleted, Before: { } before } && Category(before) == GitFileMode.Regular)
                    removed.Add(i);
                if (Changes[i] is { Kind: GitChangeKind.Added, After: { } after } && Category(after) == GitFileMode.Regular)
                    added.Add(i);
            }
            if (removed.Count == 0 || added.Count == 0) return;
            if ((long)removed.Count * added.Count > MaxPairs)
                throw new GitRenameLimitException(nameof(MaxPairs));

            var signatures = new Dictionary<ObjectId, Signature>();
            var candidates = new PriorityQueue<(int From, int To), (double Score, int NamePenalty, int To, int From)>();
            foreach (int to in added)
            {
                var target = Changes[to]!.After!.Value;
                var content = GetSignature(target.Id);
                foreach (int from in removed)
                {
                    token.ThrowIfCancellationRequested();
                    var source = Changes[from]!.Before!.Value;
                    var score = Similarity(content, GetSignature(source.Id));
                    if (score < Similar) continue;
                    Charge(128);
                    int penalty = target.Path.FileName == source.Path.FileName ? 0 : 1;
                    candidates.Enqueue((from, to), (-score, penalty, to, from));
                }
            }
            while (candidates.TryDequeue(out var pair, out var priority))
            {
                token.ThrowIfCancellationRequested();
                if (Changes[pair.From] is not null && Changes[pair.To]!.Kind == GitChangeKind.Added)
                    Pair(pair.From, pair.To, (int)-priority.Score);
            }

            Signature GetSignature(ObjectId id)
            {
                if (signatures.TryGetValue(id, out var value)) return value;
                if (signatures.Count == MaxBlobs)
                    throw new GitRenameLimitException(nameof(MaxBlobs));
                using var blob = repo.OpenBlob(id, token);
                value = Summarize(blob);
                signatures.Add(id, value);
                return value;
            }
        }

        private sealed record Signature(long Size, Dictionary<ulong, long> Counts);

        // Count bytes in line fragments of at most 64 bytes. A multiset
        // recognizes reordered lines without counting a repeated line twice
        // when the other file contains only one copy. Keep no blob contents.
        private Signature Summarize(Stream blob)
        {
            var counts = new Dictionary<ulong, long>();
            Span<byte> buffer = stackalloc byte[8192];
            int count = (int)Math.Min(blob.Length, buffer.Length);
            blob.ReadExactly(buffer[..count]);
            bool text = !buffer[..Math.Min(count, 8000)].Contains((byte)0);
            bool cr = false;
            const ulong seed = 14695981039346656037;
            ulong hash = seed;
            int length = 0;
            while (count != 0)
            {
                token.ThrowIfCancellationRequested();
                foreach (byte value in buffer[..count])
                {
                    if (cr && value != '\n') Append((byte)'\r');
                    cr = text && value == '\r';
                    if (!cr) Append(value);
                }
                count = blob.Read(buffer);
            }
            if (cr) Append((byte)'\r');
            if (length != 0) Finish();
            return new Signature(blob.Length, counts);

            void Append(byte value)
            {
                hash = unchecked((hash ^ value) * 1099511628211);
                if (++length == 64 || value == '\n') Finish();
            }

            void Finish()
            {
                if (!counts.TryGetValue(hash, out long bytes)) Charge(96);
                counts[hash] = bytes + length;
                hash = seed;
                length = 0;
            }
        }

        private double Similarity(Signature a, Signature b)
        {
            long size = Math.Max(a.Size, b.Size);
            if (size == 0 || 100.0 * Math.Min(a.Size, b.Size) < Similar * (double)size)
                return 0;
            if (a.Counts.Count > b.Counts.Count) (a, b) = (b, a);
            long shared = 0;
            foreach (var (key, bytes) in a.Counts)
            {
                token.ThrowIfCancellationRequested();
                shared += Math.Min(bytes, b.Counts.GetValueOrDefault(key));
            }
            return 100.0 * shared / size;
        }
    }
}
