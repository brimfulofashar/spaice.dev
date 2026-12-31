using System.Text;

namespace VersionControl.Git;

// Git publishes immutable tables by replacing tables.list. A reader can
// still be loading the old list while a compactor retires its files.
internal sealed class ReftableStack(string root, GitObjectFormat format)
{
    internal const int MaxTable = 32 << 20;
    private const int MaxStack = 64 << 20;
    private const int MaxList = 1 << 20;
    private readonly string _directory = Path.Combine(root, "reftable");
    private readonly string _path = Path.Combine(root, "reftable", "tables.list");
    private volatile Snapshot? _cache;
    private sealed record Snapshot(byte[] List, string[] Names, Reftable Table, int Bytes);

    private static void Check(string path)
    {
        if (new FileInfo(path).LinkTarget != null)
            throw new NotSupportedException("Filesystem links within reftable storage are unsupported.");
    }

    private Snapshot Read(bool logs, CancellationToken token)
    {
        Check(_directory);
        Check(_path);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var cached = logs ? null : _cache;
            byte[] list = MetadataFile.ReadSnapshot(_path, MaxList, cached?.List, token)
                ?? throw new InvalidDataException("Missing reftable list.");
            if (ReferenceEquals(list, cached?.List)) return cached;
            string[] names = MetadataFile.Decode(list).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (names.Length > 4096) throw new InvalidDataException("Too many reftables.");
            // A manifest append cannot change an earlier immutable table.
            // Compaction, rewrites and all writes require a fresh scan.
            if (cached != null && (cached.List.Length == 0 || cached.List[^1] != '\n' ||
                !list.AsSpan().StartsWith(cached.List)))
                cached = null;
            var table = cached == null ? new Reftable(format, logs) : new Reftable(cached.Table);
            int size = cached?.Bytes ?? 0;
            bool missing = false;
            for (int i = cached?.Names.Length ?? 0; i < names.Length; i++)
            {
                string name = names[i] = names[i].TrimEnd('\r');
                if (name.Length is < 5 or > 255 || name[0] == '.' || name.Contains("..", StringComparison.Ordinal) ||
                    !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ||
                    !(name.EndsWith(".ref", StringComparison.Ordinal) || name.EndsWith(".log", StringComparison.Ordinal)))
                    throw new InvalidDataException("Invalid reftable file name.");
                string path = Path.Combine(_directory, name);
                Check(path);
                byte[]? bytes = MetadataFile.ReadSnapshot(path, Math.Min(MaxTable, MaxStack - size), null, token);
                if (bytes == null)
                {
                    missing = true;
                    break;
                }
                size += bytes.Length;
                table.Add(bytes, token);
            }
            if (missing)
            {
                if (ReferenceEquals(list, MetadataFile.ReadSnapshot(_path, MaxList, list, token)))
                    throw new InvalidDataException("Missing listed reftable.");
                continue;
            }
            var snapshot = new Snapshot(list, names, table, size);
            if (!logs) _cache = RefStore.CacheableTable(format, size, table.Refs.Count) ? snapshot : null;
            return snapshot;
        }
        throw new IOException("The reftable list changed repeatedly during a read.");
    }

    internal Dictionary<string, GitReference> References(CancellationToken token) => Read(false, token).Table.Refs;

    internal static void Initialize(string directory, GitObjectFormat format, string branch)
    {
        GitStore.EnsureDirectory(Path.Combine(directory, "reftable"));
        var stack = new ReftableStack(directory, format);
        using var transaction = new MetadataTransaction();
        transaction.Reserve(stack._path);
        var batch = new Reftable.Batch();
        batch.Refs.Add("HEAD", new("HEAD", null, "refs/heads/" + branch));
        stack.Stage(transaction, new([], [], new(format, true), 0), batch, default);
        transaction.Publish(default);
    }

    internal Edit Lock(MetadataTransaction files, CancellationToken token)
    {
        Check(_directory);
        files.Reserve(_path);
        var snapshot = Read(true, token);
        return new Edit(snapshot.Table, batch => Stage(files, snapshot, batch, token));
    }

    internal sealed class Edit(Reftable table, Action<Reftable.Batch> write)
    {
        internal readonly Reftable Table = table;
        internal readonly Reftable.Batch Batch = new();

        internal void Stage()
        {
            if (!Batch.Empty) write(Batch);
        }
    }

    private void Stage(MetadataTransaction files, Snapshot snapshot, Reftable.Batch batch, CancellationToken token)
    {
        var table = snapshot.Table;
        bool compact = snapshot.Names.Length >= 16;
        ulong next = checked(table.Max + 1);
        ulong first = compact ? table.Min : next;
        string path = Path.Combine(_directory, $"0x{first:x12}-0x{next:x12}-{System.Security.Cryptography.RandomNumberGenerator.GetHexString(8, lowercase: true)}.ref");
        files.Reserve(path);
        if (File.Exists(path)) throw new IOException("Reftable already exists.");
        if (compact)
            foreach (string name in snapshot.Names)
            {
                string previous = Path.Combine(_directory, name);
                files.Reserve(previous);
                files.Retire(previous);
            }

        files.Stage(path, stream => table.Write(stream, batch, compact, token), token);
        // Verify the exact staged bytes, including logs, before the manifest
        // can expose them. Apply aggregate limits to the resulting stack.
        var verify = compact ? new Reftable(format, true) : table;
        int available = compact ? MaxTable : Math.Min(MaxTable, MaxStack - snapshot.Bytes);
        verify.Add(MetadataFile.ReadSnapshot(files.StagedPath(path), available, null, token)
            ?? throw new IOException("Missing staged reftable."), token);
        files.Stage(_path, stream =>
        {
            if (!compact)
                foreach (string name in snapshot.Names) stream.Write(Encoding.ASCII.GetBytes(name + "\n"));
            stream.Write(Encoding.ASCII.GetBytes(Path.GetFileName(path) + "\n"));
            if (stream.Length > MaxList) throw new InvalidDataException("Reftable list is too large.");
        }, token);
    }
}
