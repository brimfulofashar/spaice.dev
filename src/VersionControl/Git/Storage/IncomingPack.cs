namespace VersionControl.Git;

// Keep unverified files out of the object database. Readers enumerate .idx
// files, so only publish the index after its complete pack is in place.
internal sealed class IncomingPack : IDisposable
{
    private readonly string _directory;
    private readonly string _temporary;
    private readonly string _destination;
    private readonly GitObjectFormat _format;
    private readonly PackWriter _writer;
    private string? _base;

    internal int Count => _writer.Count;
    internal long Bytes { get; private set; }
    internal PackStore? VerifiedStore { get; private set; }
    internal string? PublishedBase { get; private set; }

    internal IncomingPack(GitStore destination)
    {
        _format = destination.Format;
        string objects = Path.Combine(destination.CommonDirectory, "objects");
        GitStore.EnsureDirectory(objects);
        _destination = Path.Combine(objects, "pack");
        GitStore.EnsureDirectory(_destination);
        _directory = Path.Combine(objects, "incoming-" + Guid.NewGuid().ToString("N"));
        _temporary = Path.Combine(_directory, "pack", "new");
        try
        {
            GitStore.EnsureDirectory(Path.GetDirectoryName(_temporary)!);
            _writer = new PackWriter(_temporary, _format);
        }
        catch
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
            throw;
        }
    }

    internal void Add(GitObject obj, CancellationToken token) => _writer.Add(obj, token);

    internal void Import(Stream input, byte[] checksum, IEnumerable<(ObjectId Id, long Offset)> members, CancellationToken token)
        => _writer.Import(input, checksum, members, token);

    internal void ImportSelected(Stream input, byte[] checksum, PackIndex index,
        Func<ObjectId, bool> selected, int count, Func<ObjectId, GitObject?> read, CancellationToken token) =>
        _writer.ImportSelected(input, checksum, index, selected, count, read, token);

    internal void ImportIndexed(Stream input, PackIndex index, long[] positions,
        Func<ObjectId, bool> selected, Func<ObjectId, GitObject?> read, CancellationToken token) =>
        _writer.ImportIndexed(input, index, positions, selected, read, token);

    internal void Prepare(CancellationToken token, IReadOnlyDictionary<ObjectId, GitObjectKind>? expected = null)
    {
        token.ThrowIfCancellationRequested();
        if (Count == 0) return;
        var checksum = _writer.Finish(token);
        string name = "pack-" + Convert.ToHexStringLower(checksum);
        string path = Path.Combine(_directory, "pack", name);
        Bytes = new FileInfo(_temporary).Length;
        File.Move(_temporary, path + ".pack");
        _writer.WriteIndex(path + ".idx", checksum, token);
        var store = new PackStore(_directory, _format);
        _writer.Verify(store, path + ".idx", token, expected);
        VerifiedStore = store;
        _base = path;
    }

    internal void Publish(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Count == 0) return;
        string source = _base ?? throw new InvalidOperationException("Pack has not been verified.");
        string target = Path.Combine(_destination, Path.GetFileName(source));
        using var reservation = new GitLockFile(target + ".idx");
        bool installed = false;
        try
        {
            if (File.Exists(target + ".pack")) Compare(".pack");
            else
            {
                File.Move(source + ".pack", target + ".pack");
                installed = true;
            }
            if (File.Exists(target + ".idx")) Compare(".idx");
            else File.Move(source + ".idx", target + ".idx");
            PublishedBase = target;
        }
        catch
        {
            if (installed && !File.Exists(target + ".idx")) File.Delete(target + ".pack");
            throw;
        }

        void Compare(string extension)
        {
            if (new FileInfo(target + extension).LinkTarget != null)
                throw new IOException("Unexpected link at pack destination.");
            using var existing = File.OpenRead(target + extension);
            using var incoming = File.OpenRead(source + extension);
            if (existing.Length != incoming.Length) throw new InvalidDataException("Pack destination collision.");
            Span<byte> a = stackalloc byte[8192], b = stackalloc byte[8192];
            while (incoming.Position < incoming.Length)
            {
                token.ThrowIfCancellationRequested();
                int n = (int)Math.Min(a.Length, incoming.Length - incoming.Position);
                existing.ReadExactly(a[..n]);
                incoming.ReadExactly(b[..n]);
                if (!a[..n].SequenceEqual(b[..n])) throw new InvalidDataException("Pack destination collision.");
            }
        }
    }

    public void Dispose()
    {
        _writer.Dispose();
        Directory.Delete(_directory, recursive: true);
    }
}
