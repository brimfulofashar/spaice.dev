namespace VersionControl.Git;

internal sealed class WorktreeWriter(GitStore repo, WorktreePaths paths, WorktreeAttributes attributes,
    PackStore.Cursor cursor)
{
    // Only for a newly initialized directory still private to the clone.
    internal static void Populate(GitStore repository, ObjectId tip, CancellationToken token)
    {
        var paths = new WorktreePaths(repository);
        var entries = paths.Validate(repository.EnumerateFiles(tip, token), token);
        var attributes = new WorktreeAttributes(repository, paths, entries, token);
        using var cursor = repository.OpenCursor();
        var writer = new WorktreeWriter(repository, paths, attributes, cursor);
        using var index = new GitLockFile(Path.Combine(repository.GitDirectory, "index"));
        var stats = new Dictionary<GitTreeEntry, IndexStat>();
        foreach (var (name, file) in entries)
        {
            token.ThrowIfCancellationRequested();
            string path = paths.Full(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            writer.Create(name, file, path, token);
            if (file.Mode is GitFileMode.Regular or GitFileMode.Executable)
                stats[file] = IndexStat.FromFile(path);
        }
        WorktreeIndex.Write(index.Content, repository.Format, entries.Values.Select(x => new GitIndexEntry(x)).ToArray(),
            token, repository.InitialIndexVersion(), stats);
        index.Prepare(repository.SyncIndex);
        index.Commit(overwrite: false);
    }

    internal void Create(string name, GitTreeEntry entry, string destination, CancellationToken token,
        List<GitPath>? replacing = null)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Mode == GitFileMode.GitLink)
        {
            GitStore.EnsureDirectory(destination);
            return;
        }

        using var blob = repo.ReadBlob(entry.Id, token, cursor);
        var stream = blob.Content;
        if (entry.Mode == GitFileMode.SymbolicLink && paths.Symlinks)
        {
            File.CreateSymbolicLink(destination, WorktreePaths.LinkTarget(stream, name));
            return;
        }
        var conversion = entry.Mode == GitFileMode.SymbolicLink ? default : attributes.For(name, token);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, BufferSize = 1 };
        if (!OperatingSystem.IsWindows() && entry.Mode == GitFileMode.Executable)
            options.UnixCreateMode = (UnixFileMode)0x1ff;
        // Resolve the blob and attributes before unlinking the old file.
        // CreateNew also refuses a link or file inserted after removal.
        if (replacing != null)
        {
            token.ThrowIfCancellationRequested();
            paths.RemoveTracked(name, DiskKind.File, replacing);
        }
        using var output = new FileStream(destination, options);
        conversion.Checkout(stream, output, token);
    }

    internal bool Matches(string name, GitTreeEntry entry, DiskKind kind, CancellationToken token,
        Dictionary<GitTreeEntry, IndexStat>? stats = null)
    {
        string path = paths.Full(name);
        if (entry.Mode == GitFileMode.GitLink) return kind == DiskKind.Directory;
        if (entry.Mode == GitFileMode.SymbolicLink && paths.Symlinks)
        {
            using var link = repo.ReadBlob(entry.Id, token, cursor);
            return kind == DiskKind.Link && new FileInfo(path).LinkTarget == WorktreePaths.LinkTarget(link.Content, name);
        }
        if (kind != DiskKind.File) return false;
        if (!OperatingSystem.IsWindows() && paths.FileMode && entry.Mode != GitFileMode.SymbolicLink &&
            File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute) != (entry.Mode == GitFileMode.Executable))
            return false;
        var current = stats == null || entry.Mode == GitFileMode.SymbolicLink ? default : IndexStat.FromFile(path);
        var conversion = entry.Mode == GitFileMode.SymbolicLink ? default : attributes.For(name, token);
        using var disk = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        // Without newline conversion the index ID already describes the
        // expected bytes. Only strict verification needs the stored blob too.
        if (!conversion.Crlf && !repo.FullVerification)
        {
            if (WorktreeReader.HashBlob(disk, repo.Format, token) != entry.Id || disk.ReadByte() != -1) return false;
        }
        else
        {
            using var blob = repo.ReadBlob(entry.Id, token, cursor);
            using var compare = new Comparison(disk);
            conversion.Checkout(blob.Content, compare, token);
            if (!compare.Equal || disk.ReadByte() != -1) return false;
        }
        if (current != default) IndexStat.Record(stats!, entry, current);
        return true;
    }

    private sealed class Comparison(Stream disk) : Stream
    {
        internal bool Equal { get; private set; } = true;
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (!Equal || buffer.IsEmpty) return;
            Span<byte> actual = stackalloc byte[4096];
            while (!buffer.IsEmpty)
            {
                int n = disk.Read(actual[..Math.Min(actual.Length, buffer.Length)]);
                if (n == 0 || !actual[..n].SequenceEqual(buffer[..n]))
                {
                    Equal = false;
                    return;
                }
                buffer = buffer[n..];
            }
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
