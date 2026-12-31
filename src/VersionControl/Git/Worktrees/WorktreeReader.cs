using System.Security.Cryptography;

namespace VersionControl.Git;

// Read the bytes Git would store when the index cannot establish a clean file.
internal sealed class WorktreeReader(GitStore repo, WorktreePaths paths,
    Dictionary<string, GitTreeEntry> index, CancellationToken token,
    Dictionary<GitTreeEntry, IndexStat>? stats = null)
{
    private readonly WorktreeAttributes _attributes = new(repo, paths, index, token, preferWorking: true);

    private string? _stagingParent;

    internal IEnumerable<GitChange> Changes(HashSet<GitPath>? conflicts = null,
        Func<Stream, byte[]>? inspect = null)
    {
        string? checkedParent = null;
        foreach (var (name, entry) in index)
        {
            token.ThrowIfCancellationRequested();
            if (conflicts?.Contains(entry.Path) == true ||
                paths.MatchesIndex(name, entry, stats, _attributes, ref checkedParent, token, exact: false, index)) continue;
            var disk = Read(name, entry, false, inspect);
            if (disk != entry) yield return new GitChange(entry, disk);
        }
    }

    internal GitTreeEntry? Read(string name, GitTreeEntry? previous, bool write,
        Func<Stream, byte[]>? inspect = null)
    {
        token.ThrowIfCancellationRequested();
        // Staging must protect nested repositories even when tracked.
        // Recheck changed files through the normal write and verification path.
        if (write && previous is { } staged &&
            paths.MatchesIndex(name, staged, stats, _attributes, ref _stagingParent, token, exact: false)) return staged;
        var kind = paths.Inspect(name, !write && previous.HasValue ? index : null);
        if (kind == DiskKind.Missing) return null;
        if (kind == DiskKind.Directory)
        {
            if (previous?.Mode == GitFileMode.GitLink) return previous;
            if (paths.Nested(name)) throw new GitWorktreeConflictException(name);
            return null;
        }

        string path = paths.Full(name);
        if (kind == DiskKind.Link)
        {
            var target = new FileInfo(path).LinkTarget ?? throw new IOException("Cannot read symbolic link.");
            using var link = new MemoryStream(WorktreePaths.Utf8.GetBytes(target));
            if (write)
            {
                WorktreePaths.LinkTarget(link, name);
                link.Position = 0;
            }
            return FileEntry(link, GitFileMode.SymbolicLink);
        }

        var mode = GitFileMode.Regular;
        if (!paths.Symlinks && previous?.Mode == GitFileMode.SymbolicLink) mode = GitFileMode.SymbolicLink;
        else if (!OperatingSystem.IsWindows() && paths.FileMode
            ? File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute)
            : previous?.Mode == GitFileMode.Executable)
            mode = GitFileMode.Executable;

        // All reads below supply their own buffer. A per-file FileStream
        // buffer dominates allocation for repositories full of small files.
        using var disk = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        long length = disk.Length;
        var conversion = mode == GitFileMode.SymbolicLink ? default : _attributes.For(name, token);
        using var normalized = conversion.Clean(disk, repo, previous, token, out var rawId);
        var entry = FileEntry(normalized ?? disk, mode, rawId);
        if (disk.Length != length) throw new IOException("Working file changed length while reading.");
        return entry;

        GitTreeEntry FileEntry(Stream content, GitFileMode fileMode, ObjectId? knownId = null)
        {
            var id = knownId ?? HashBlob(content, repo.Format, token);
            if (inspect != null && id != previous?.Id)
            {
                content.Position = 0;
                // Verify the exact bytes that the diff will consume. A third
                // read of the path could miss an intervening same-size edit.
                byte[] captured = inspect(content);
                if (HashBlob(content, repo.Format, token, captured) != id)
                    throw new IOException("Working file changed during comparison.");
            }
            if (write && id != previous?.Id)
            {
                content.Position = 0;
                repo.WriteObject(GitObjectKind.Blob, content, content.Length, id, token);
            }
            return new(previous?.Path ?? new GitPath(name), fileMode, id);
        }
    }

    internal static ObjectId HashBlob(Stream content, GitObjectFormat format, CancellationToken token,
        ReadOnlyMemory<byte>? captured = null)
    {
        long length = content.Length;
        if (captured == null && length <= GitObject.BufferedLimit)
        {
            Span<byte> bytes = stackalloc byte[(int)length];
            content.ReadExactly(bytes);
            return GitObject.HashPayload(format, GitObjectKind.Blob, bytes);
        }
        Span<byte> digest = stackalloc byte[32];
        using var hash = IncrementalHash.CreateHash(format.HashAlgorithm());
        Span<byte> prefix = stackalloc byte[32];
        hash.AppendData(prefix[..GitObject.WriteHeader(prefix, GitObjectKind.Blob, length)]);
        // Keep the prefix used for binary detection or patch generation.
        // Hash it together with the remainder from the same open stream.
        if (captured is { } data)
        {
            if (data.Length > length) throw new IOException("Working file changed length while reading.");
            hash.AppendData(data.Span);
            content.Position = data.Length;
            length -= data.Length;
        }
        GitObject.CopyAndHash(content, Stream.Null, length, hash, token);
        return new ObjectId(digest[..hash.GetHashAndReset(digest)]);
    }
}
