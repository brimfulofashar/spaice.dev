namespace VersionControl.Git;

internal sealed partial class RefStore
{
    private sealed partial class PackedTable(TimeProvider clock)
    {
        internal sealed class Snapshot(byte[] bytes, Dictionary<string, GitReference>? references,
            int sortedStart, GitObjectFormat format)
        {
            private readonly Validated? _validated;

            internal Snapshot(Validated table) : this(table.Bytes, null, table.Start, table.Format) =>
                _validated = table;

            internal readonly byte[] Bytes = bytes;
            internal readonly Dictionary<string, GitReference>? References = references;
            internal readonly int SortedStart = sortedStart;
            internal volatile Stamp? Stamp;
            internal SnapshotPaths? Paths;
            internal long Retry;
            internal int Lookups;

            // A lookup can try five spellings per endpoint. Keep a bounded
            // set of results, including misses, for the immutable byte table.
            private sealed record Match(string Name, GitReference? Value);
            private readonly Match?[]? _matches = references == null ? new Match?[32] : null;

            internal GitReference? GetValueOrDefault(string name)
            {
                if (References != null) return References.GetValueOrDefault(name);
                var matches = _matches!;
                int slot = name.GetHashCode() & (matches.Length - 1);
                for (int i = 0; i < matches.Length; i++)
                {
                    var match = Volatile.Read(ref matches[slot]);
                    if (match == null) break;
                    if (match.Name == name) return match.Value;
                    slot = (slot + 1) & (matches.Length - 1);
                }

                int width = 2 * format.ByteLength();
                var record = FindRecord(Bytes, name, width, SortedStart, out _, out bool hit);
                // The record includes the preceding newline and any peel.
                var value = hit ? Decode(record[1..], name, out _) : null;
                if (value != null && value.Name != name) return null;
                Volatile.Write(ref matches[slot], new Match(name, value));
                return value;
            }

            // Only for validated sorted records, with a final LF on every line.
            private GitReference Decode(ReadOnlySpan<byte> record, string? name, out int length)
            {
                int width = 2 * format.ByteLength();
                int end = record.IndexOf((byte)'\n');
                // A query containing an unpaired surrogate can encode to the
                // same bytes as a stored replacement character.
                if (name == null || !System.Text.Ascii.IsValid(name))
                    name = MetadataFile.Decode(record[(width + 1)..end].TrimEnd((byte)'\r'));
                var id = ObjectId.FromHeader(record[..width], format);
                length = end + 1;
                ObjectId? peeled = null;
                if (length < record.Length && record[length] == '^')
                {
                    peeled = ObjectId.FromHeader(record.Slice(length + 1, width), format);
                    length += record[length..].IndexOf((byte)'\n') + 1;
                }
                return new GitReference(name, id, peeledId: peeled);
            }

            internal Dictionary<string, GitReference> Materialize(CancellationToken token)
            {
                var result = new Dictionary<string, GitReference>(_validated!.Count, StringComparer.Ordinal);
                for (int position = SortedStart; position < Bytes.Length;)
                {
                    token.ThrowIfCancellationRequested();
                    var reference = Decode(Bytes.AsSpan(position), null, out int length);
                    result.Add(reference.Name, reference);
                    position += length;
                }
                return result;
            }
        }

        internal sealed class SnapshotPaths(string path, string directory)
        {
            internal readonly FileInfo Table = new(path);
            internal readonly DirectoryInfo Parent = new(directory);
        }

        // File creation times can match even after replacement. Git's
        // rename also changes the timestamp of the containing directory.
        internal sealed record Stamp(DateTime Written, DateTime Created, DateTime DirectoryTime, long Expires);

        private bool IsStable(Snapshot cached, string path, string directory, CancellationToken token)
        {
            if (!OperatingSystem.IsLinux() || cached.SortedStart == 0) return false;
            var stamp = cached.Stamp;
            long now = clock.GetTimestamp();
            if (stamp == null)
            {
                if (now < Volatile.Read(ref cached.Retry)) return false;
                // Amortize a full comparison across frequent lookups. A
                // single name in a large table only needs a few records.
                if (Interlocked.Increment(ref cached.Lookups) <= cached.Bytes.Length / 16384) return false;
            }
            else if (now >= stamp.Expires)
            {
                cached.Stamp = null;
                return false;
            }
            // Refresh both entries while we have exclusive use of them.
            var paths = Interlocked.Exchange(ref cached.Paths, null) ?? new SnapshotPaths(path, directory);
            var file = paths.Table;
            file.Refresh();
            if ((file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                file.Length != cached.Bytes.Length) return false;
            var written = file.LastWriteTimeUtc;
            var created = file.CreationTimeUtc;
            paths.Parent.Refresh();
            if ((paths.Parent.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            var parent = paths.Parent.LastWriteTimeUtc;
            Volatile.Write(ref cached.Paths, paths);
            if (stamp != null && stamp.Written == written && stamp.Created == created &&
                stamp.DirectoryTime == parent) return true;

            return ConfirmStamp(cached, path, token, stamp, now, written, created, parent);
        }

        private bool ConfirmStamp(Snapshot cached, string path, CancellationToken token, Stamp? stamp,
            long now, DateTime written, DateTime created, DateTime parent)
        {
            // Recheck the relevant records while a table is changing.
            // Avoid a full comparison per request on a busy repository.
            long expires = now + clock.TimestampFrequency;
            Volatile.Write(ref cached.Retry, expires);
            Interlocked.Exchange(ref cached.Lookups, 0);
            cached.Stamp = null;
            if (stamp != null) return false;
            var cutoff = clock.GetUtcNow().UtcDateTime.AddSeconds(-1);
            if (written >= cutoff || created >= cutoff || parent >= cutoff ||
                parent.Ticks % TimeSpan.TicksPerSecond == 0) return false;

            // Confirm all bytes after sampling the stamps before trusting
            // them for a future lookup. A rename can race this read.
            if (MetadataFile.ReadSnapshot(path, MaxTableBytes, cached.Bytes, token, compareOnly: true) == null)
                return false;
            cached.Stamp = new Stamp(written, created, parent, expires);
            return true;
        }

        private volatile Snapshot? _last;

        private void Remember(Snapshot? snapshot)
        {
            if (snapshot != null) snapshot.Retry = clock.GetTimestamp() + clock.TimestampFrequency;
            _last = snapshot;
        }

        internal bool HasSnapshot => _last != null;

        // Readers may share immutable validated bytes, never stamps or lookup results.
        // Entries are weak so opening many repositories does not pin their tables.
        internal sealed record Validated(string Path, GitObjectFormat Format, byte[] Bytes, int Start, int Count);
        private static readonly WeakReference<Validated>[] Tables =
            Enumerable.Range(0, 16).Select(_ => new WeakReference<Validated>(null!)).ToArray();
        private static int _nextTable;

        private static Validated? FindTable(string path, GitObjectFormat format)
        {
            int latest = Volatile.Read(ref _nextTable);
            for (int i = 0; i < Tables.Length; i++)
            {
                var slot = Tables[(latest - i) & (Tables.Length - 1)];
                if (slot.TryGetTarget(out var table) && table.Path == path && table.Format == format)
                    return table;
            }
            return null;
        }

        internal bool HasReplacements(string path, GitObjectFormat format)
        {
            var table = FindTable(path, format);
            // ReadSnapshot compares every byte on one newly opened handle.
            var bytes = MetadataFile.ReadSnapshot(path, MaxTableBytes, table?.Bytes, default);
            if (bytes == null) return false;
            if (table == null || !ReferenceEquals(bytes, table.Bytes))
            {
                int start = SortedStart(bytes);
                if (bytes.Length <= 4096 || start == 0 || !ValidateSorted(bytes, start, format, out int count))
                    return Parse(bytes, format, default).Keys.Any(name => name.StartsWith("refs/replace/", StringComparison.Ordinal));

                table = new Validated(path, format, bytes, start, count);
                int slot = Interlocked.Increment(ref _nextTable) & (Tables.Length - 1);
                Tables[slot].SetTarget(table);
            }
            Remember(new Snapshot(table));
            return false;
        }

        internal Snapshot? CheckCandidates(string path, RepositoryLayout layout, CancellationToken token,
            ReadOnlySpan<Files.Candidate> first, ReadOnlySpan<Files.Candidate> second,
            out Dictionary<string, GitReference>? changes)
        {
            changes = null;
            var cached = _last;
            if (cached == null) return null;
            if (IsStable(cached, path, layout.CommonDirectory, token)) return cached;
            if (cached.Bytes.Length <= 4096) return null;
            var format = layout.Format;
            var table = cached.Bytes.AsSpan();
            // On an unsorted table only exact hits are conclusive.
            // Both qualified endpoints can hit on the same handle.
            // Short names still need proof that other spellings are absent.
            bool single = first.Length == 1 && second.IsEmpty;
            int records = single && cached.References != null ? 0 : cached.SortedStart;
            if (records == 0 && !single && (first.Length != 1 || second.Length != 1)) return null;
            Span<(int Start, int End)> ranges = stackalloc (int, int)[1 + first.Length + second.Length];
            int count = 0;
            if (records != 0 && !single) ranges[count++] = (0, records);
            for (int i = 0; i < first.Length + second.Length; i++)
            {
                var candidate = i < first.Length ? first[i] : second[i - first.Length];
                if (candidate.Loose != null || candidate.Target.IsPrivate) continue;
                string name = candidate.Target.Value;
                var record = FindRecord(table, name, 2 * format.ByteLength(), records, out int offset, out bool hit);
                if (record.IsEmpty || record.Length > 1024 || (!hit && cached.References?.ContainsKey(name) == true))
                    return null;
                // Only absence needs the sorted header for a single qualified name.
                if (single && !hit) ranges[count++] = (0, records);
                int end = offset + record.Length;
                // Adjacent candidates often occupy the very same records.
                int j = 0;
                for (; j < count; j++)
                {
                    var r = ranges[j];
                    if (end < r.Start || offset > r.End) continue;
                    ranges[j] = (Math.Min(offset, r.Start), Math.Max(end, r.End));
                    break;
                }
                if (j == count) ranges[count++] = (offset, end);
            }
            if (count == 0 || !Files.HasTable(path, cached: true)) return null;
            try
            {
                using var file = RepositoryFile.OpenRead(path, FileShare.ReadWrite);
                if (RandomAccess.GetLength(file) != table.Length) return null;
                Dictionary<string, GitReference>? updated = null;
                Span<byte> bytes = stackalloc byte[2048];
                foreach (var (start, end) in ranges[..count])
                {
                    if (end - start > bytes.Length) return null;
                    var actual = bytes[..(end - start)];
                    file.ReadExactly(actual, start);
                    if (actual.SequenceEqual(table[start..end])) continue;
                    // If only direct IDs moved, retain just the names that
                    // this lookup will consult. Never mutate the snapshot.
                    if (updated == null)
                    {
                        updated = new Dictionary<string, GitReference>(StringComparer.Ordinal);
                        Select(cached, first, updated);
                        Select(cached, second, updated);
                    }
                    if (TryUpdateIds(cached, actual, format, token, start, updated) == null)
                        return null;
                }
                changes = updated;
                return updated == null ? cached : null;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
        }

        private static void Select(Snapshot cached, ReadOnlySpan<Files.Candidate> candidates,
            Dictionary<string, GitReference> matches)
        {
            foreach (var candidate in candidates)
                if (cached.GetValueOrDefault(candidate.Target.Value) is { } reference)
                    matches[reference.Name] = reference;
        }

        private static ReadOnlySpan<byte> FindRecord(ReadOnlySpan<byte> table, string name, int width,
            int records, out int offset, out bool hit)
        {
            // Search the validated snapshot in Git's byte order.
            hit = false;
            offset = 0;
            Span<byte> key = stackalloc byte[512];
            if (!System.Text.Encoding.UTF8.TryGetBytes(name, key, out int size)) return default;
            key = key[..size];
            int low = records, high = table.Length;
            while (low < high)
            {
                int middle = (low + high) / 2;
                int start = table[..middle].LastIndexOf((byte)'\n') + 1;
                if (table[start] == '^' && start > low)
                    start = table[..(start - 1)].LastIndexOf((byte)'\n') + 1;
                int n = table[start..].IndexOf((byte)'\n');
                if (n <= width || table[start] == '#' || table[start + width] != ' ') return default;
                int end = start + n + 1;
                if (end < table.Length && table[end] == '^')
                {
                    int peeled = table[end..].IndexOf((byte)'\n');
                    if (peeled < 0) return default;
                    end += peeled + 1;
                }
                int order = table.Slice(start + width + 1, n - width - 1).TrimEnd((byte)'\r').SequenceCompareTo(key);
                if (order < 0) low = end;
                else if (order > 0) high = start;
                else
                {
                    // Include both delimiters and the next line's first
                    // byte, so adding a peeled ID also invalidates the hit.
                    if (start > 0) start--;
                    if (end < table.Length) end++;
                    offset = start;
                    hit = true;
                    return table[start..end];
                }
            }
            // In a sorted table a missing name belongs between two
            // adjacent records, or before the first or after the last.
            // Check the previous record (including its peeled ID)
            // and the next name. The latter's peeled ID is irrelevant.
            if (records == 0 || low != high) return default;
            int from = low, to = low;
            if (low > records)
            {
                from = table[..(low - 1)].LastIndexOf((byte)'\n') + 1;
                if (table[from] == '^' && from > records)
                    from = table[..(from - 1)].LastIndexOf((byte)'\n') + 1;
                if (from < records || table[from] == '#') return default;
                from--;
            }
            if (low < table.Length)
            {
                int newline = table[low..].IndexOf((byte)'\n');
                if (newline <= width || table[low] == '#') return default;
                to = low + newline + 1;
            }
            offset = from;
            return table[from..to];
        }

        internal Dictionary<string, GitReference> Read(string path, GitObjectFormat format, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var cached = _last;
            var bytes = MetadataFile.ReadSnapshot(path, MaxTableBytes, cached?.Bytes, token);
            if (bytes is null)
            {
                _last = null;
                return [];
            }
            if (cached != null && ReferenceEquals(bytes, cached.Bytes))
            {
                if (cached.References != null) return cached.References;
                var all = cached.Materialize(token);
                Remember(new Snapshot(bytes, all, cached.SortedStart, format));
                return all;
            }
            if (cached?.References != null && bytes.Length == cached.Bytes.Length &&
                TryUpdateIds(cached, bytes, format, token) is { } updated)
            {
                Remember(new Snapshot(bytes, updated, cached.SortedStart, format));
                return updated;
            }
            return Parse(bytes, format, token);
        }

        private Dictionary<string, GitReference> Parse(byte[] bytes, GitObjectFormat format, CancellationToken token)
        {
            var result = new Dictionary<string, GitReference>(StringComparer.Ordinal);
            int records = SortedStart(bytes);
            string? last = null;
            GitReference? previous = null;
            var text = MetadataFile.Decode(bytes).AsSpan();
            foreach (var range in text.Split('\n'))
            {
                token.ThrowIfCancellationRequested();
                var line = text[range].TrimEnd('\r');
                if (line.IsEmpty || line[0] == '#')
                {
                    previous = null;
                    continue;
                }
                if (line[0] == '^')
                {
                    if (previous is null)
                        throw new InvalidDataException("Unexpected peeled reference.");
                    result[previous.Name] = new(previous.Name, previous.Id, peeledId: ParseId(line[1..], format));
                    previous = null;
                    continue;
                }
                var space = line.IndexOf(' ');
                if (space < 0)
                    throw new InvalidDataException("Malformed packed reference.");
                var id = ParseId(line[..space], format);
                var name = RefName.FromStorage(line[(space + 1)..].ToString());
                if (records != 0 && last != null && CompareNames(last, name.Value) >= 0) records = 0;
                last = name.Value;
                previous = new GitReference(name.Value, id);
                if (name.IsPrivate || !result.TryAdd(name.Value, previous))
                    throw new InvalidDataException("Private or duplicate packed reference.");
            }
            // Bound both the UTF-8 data and the number of decoded entries.
            Remember(CacheableTable(format, bytes.Length, result.Count) ? new Snapshot(bytes, result, records, format) : null);
            return result;
        }

        private static int SortedStart(ReadOnlySpan<byte> bytes)
        {
            int end = bytes.IndexOf((byte)'\n');
            if (end < 0 || !bytes.StartsWith("# pack-refs with:"u8)) return 0;
            var header = bytes[..end].TrimEnd((byte)'\r');
            return header.IndexOf(" sorted "u8) >= 0 || header.EndsWith(" sorted"u8) ? end + 1 : 0;
        }

        // Compare a complete table or a window containing full records. Only
        // accept changes inside existing direct IDs. On a partial read
        // the caller supplies the subset needed for this lookup.
        private static Dictionary<string, GitReference>? TryUpdateIds(Snapshot prior, ReadOnlySpan<byte> bytes,
            GitObjectFormat format, CancellationToken token, int startOffset = 0,
            Dictionary<string, GitReference>? updated = null)
        {
            ReadOnlySpan<byte> old = prior.Bytes.AsSpan(startOffset, bytes.Length);
            int width = 2 * format.ByteLength();
            Span<byte> digest = stackalloc byte[32];
            for (int offset = 0; offset < old.Length;)
            {
                token.ThrowIfCancellationRequested();
                int change = offset + old[offset..].CommonPrefixLength(bytes[offset..]);
                if (change == old.Length) break;
                int start = old[..change].LastIndexOf((byte)'\n') + 1;
                int space = start + width;
                if (change >= space || space >= old.Length || old[space] != ' ' ||
                    !char.IsAsciiHexDigit((char)old[start]) ||
                    Convert.FromHexString(bytes[start..space], digest, out _, out int count) != System.Buffers.OperationStatus.Done ||
                    !digest[..count].ContainsAnyExcept((byte)0))
                    return null;

                var name = old[(space + 1)..];
                int newline = name.IndexOf((byte)'\n');
                if (newline >= 0) name = name[..newline];
                var key = MetadataFile.Decode(name.TrimEnd((byte)'\r'));
                if (prior.GetValueOrDefault(key) is not { } reference) return null;
                // Other operations may still be enumerating the prior dictionary.
                updated ??= new Dictionary<string, GitReference>(prior.References!, StringComparer.Ordinal);
                updated[reference.Name] = new(reference.Name, new ObjectId(digest[..count]), peeledId: reference.PeeledId);
                offset = space;
            }
            return updated;
        }
    }
}
