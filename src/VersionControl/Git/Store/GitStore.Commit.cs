using System.Security.Cryptography;
using System.Text;

namespace VersionControl.Git;

/// <summary>Controls creation of a commit from the index.</summary>
internal sealed class GitCommitOptions
{
    /// <summary>Stage modified and deleted tracked files in the same transaction.</summary>
    public bool IncludeTracked { get; init; }
    /// <summary>Replace HEAD using its ordered parents and the supplied identities and message.</summary>
    public bool Amend { get; init; }
    /// <summary>Permit an empty initial tree or an unchanged tree.</summary>
    public bool AllowEmpty { get; init; }
    /// <summary>Optional encoding header. Message bytes are never transcoded.</summary>
    public string? EncodingName { get; init; }
}

internal sealed partial class GitStore
{
    private static readonly UTF8Encoding HeaderEncoding = new(false, true);
    private const int MaxWriteTreeDepth = 512;

    /// <summary>Writes a tree from a flat set of files with full repository paths. Preserves raw names and gitlinks.</summary>
    public ObjectId WriteTree(IReadOnlyList<GitTreeEntry> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        cancellationToken.ThrowIfCancellationRequested();
        return WriteVerifiedTree(files.OrderBy(f => f.Path).ToArray(), cancellationToken);
    }

    private ObjectId WriteVerifiedTree(GitTreeEntry[] ordered, CancellationToken cancellationToken,
        Dictionary<ObjectId, GitObjectKind>? verified = null)
    {
        // Most folders are as in an earlier tree. Writing those again would wait for the disk once for each of them.
        using var cursor = new PackStore.Cursor(_packs);
        var root = BuildTree(ordered, cancellationToken, WriteNewTree);
        VisitObjects([root], ObjectWalk.Snapshot, null, cancellationToken, visited: verified);
        return root;

        ObjectId WriteNewTree(ReadOnlySpan<byte> body)
        {
            var id = GitObject.HashPayload(Format, GitObjectKind.Tree, body);
            return verified?.GetValueOrDefault(id) == GitObjectKind.Tree || cursor.Contains(id, cancellationToken, _loose) ? id
                : WriteObject(GitObjectKind.Tree, body, id, cancellationToken);
        }
    }

    // A checkout can carry staged edits. Reconstruct the tree ID from the
    // validated index without publishing anything, including staged trees.
    internal bool IndexMatchesTree(GitTreeEntry[] files, ObjectId tree, CancellationToken token)
    {
        if (files.Any(f => f.Path.Bytes.Count((byte)'/') > MaxWriteTreeDepth)) return false;
        using var cursor = new PackStore.Cursor(_packs);
        using var hash = IncrementalHash.CreateHash(Format.HashAlgorithm());
        bool present = true;
        return BuildTree(files, token, HashTree) == tree && present;

        ObjectId HashTree(ReadOnlySpan<byte> body)
        {
            Span<byte> header = stackalloc byte[32];
            hash.AppendData(header[..GitObject.WriteHeader(header, GitObjectKind.Tree, body.Length)]);
            hash.AppendData(body);
            Span<byte> digest = stackalloc byte[32];
            var id = new ObjectId(digest[..hash.GetHashAndReset(digest)]);
            present = present && cursor.Contains(id, token, _loose);
            return id;
        }
    }

    private ObjectId BuildTree(GitTreeEntry[] files, CancellationToken cancellationToken,
        Func<ReadOnlySpan<byte>, ObjectId>? hashTree = null)
    {
        int i = 0;
        return DirectoryTree(default, 0);

        // A path-sorted index already places a directory at its Git tree
        // sort position, including the implied '/' after its basename.
        ObjectId DirectoryTree(ReadOnlySpan<byte> prefix, int depth)
        {
            if (depth > MaxWriteTreeDepth) throw new NotSupportedException($"Tree exceeds {MaxWriteTreeDepth} levels.");
            using var body = new MemoryStream();
            Span<byte> id = stackalloc byte[Format.ByteLength()];
            var names = new HashSet<GitPath>();
            while (i < files.Length && files[i].Path.Bytes.StartsWith(prefix))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var file = files[i];
                var rest = file.Path.Bytes[prefix.Length..];
                int slash = rest.IndexOf((byte)'/');
                var name = slash < 0 ? file.Path.FileName : new GitPath(rest[..slash]);
                if (name.Bytes.IsEmpty || !names.Add(name) || name.Bytes.SequenceEqual(".git"u8))
                    throw new ArgumentException("Invalid or colliding tree paths.", nameof(files));
                GitFileMode mode;
                ObjectId target;
                if (slash < 0)
                {
                    CheckFormat(file.Id);
                    mode = file.Mode;
                    if (mode == GitFileMode.Directory) throw new ArgumentException("Expected a file path.", nameof(files));
                    target = file.Id;
                    i++;
                }
                else
                {
                    mode = GitFileMode.Directory;
                    target = DirectoryTree(file.Path.Bytes[..(prefix.Length + slash + 1)], depth + 1);
                }
                body.Write(mode switch
                {
                    GitFileMode.Directory => "40000 "u8,
                    GitFileMode.Regular => "100644 "u8,
                    GitFileMode.Executable => "100755 "u8,
                    GitFileMode.SymbolicLink => "120000 "u8,
                    GitFileMode.GitLink => "160000 "u8,
                    _ => throw new ArgumentException("Invalid file mode.", nameof(files))
                });
                body.Write(name.Bytes);
                body.WriteByte(0);
                target.CopyTo(id);
                body.Write(id);
                if (body.Length > 64 << 20) throw new NotSupportedException("Tree exceeds 64 MiB.");
            }
            var bytes = body.GetBuffer().AsSpan(0, (int)body.Length);
            return hashTree != null ? hashTree(bytes)
                : WriteObject(GitObjectKind.Tree, bytes, cancellationToken: cancellationToken);
        }
    }

    /// <summary>Writes the resolved index as a tree, leaving refs untouched.</summary>
    public ObjectId WriteIndexTree(CancellationToken cancellationToken = default) =>
        IndexTree(ReadIndex(cancellationToken), cancellationToken);

    /// <summary>Writes the resolved index as a tree. What the given commit's tree holds is taken to be there and intact:
    /// only new objects are written and verified, instead of every file of the repository.</summary>
    public ObjectId WriteIndexTree(ObjectId knownCommit, CancellationToken cancellationToken = default)
    {
        var entries = ReadIndex(cancellationToken);
        // Lists the trees and the blobs in them, without reading the blobs.
        var known = VisitObjects([ReadCommit(knownCommit, cancellationToken).TreeId], ObjectWalk.Selection, null, cancellationToken);
        return IndexTree(entries, cancellationToken, known);
    }

    private ObjectId IndexTree(IReadOnlyList<GitIndexEntry> entries, CancellationToken token, Dictionary<ObjectId, GitObjectKind>? known = null)
    {
        if (entries.Any(e => e.Stage != GitIndexStage.Resolved)) throw new InvalidOperationException("The index contains unresolved conflicts.");
        return WriteVerifiedTree(entries.Select(e => e.File).ToArray(), token, known);
    }

    /// <summary>Writes a commit from an explicit tree and ordered parents without moving a ref.
    /// The caller supplies the complete message including any final newline.</summary>
    public ObjectId WriteCommit(ObjectId tree, IReadOnlyList<ObjectId> parents, GitIdentity author,
        GitIdentity committer, ReadOnlySpan<byte> message, string? encodingName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(committer);
        cancellationToken.ThrowIfCancellationRequested();
        CheckSigning("commit");
        if (encodingName is { } encoding && (encoding.Length is 0 or > 255 ||
            encoding.Any(c => c is < '!' or > '~')))
            throw new ArgumentException("Invalid encoding header.", nameof(encodingName));
        using (var obj = ReadObject(tree, cancellationToken))
            if (obj.Kind != GitObjectKind.Tree) throw new ArgumentException("Expected a tree.", nameof(tree));
        var header = new StringBuilder($"tree {tree}\n");
        var seen = new HashSet<ObjectId>();
        foreach (var parent in parents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(parent)) throw new ArgumentException("Duplicate parent.", nameof(parents));
            ReadCommit(parent, cancellationToken);
            header.Append("parent ").Append(parent).Append('\n');
            if (header.Length > 64 << 20) throw new NotSupportedException("Commit header exceeds 64 MiB.");
        }
        header.Append("author ").Append(author.Format()).Append("\ncommitter ").Append(committer.Format()).Append('\n');
        if (encodingName != null) header.Append("encoding ").Append(encodingName).Append('\n');
        return WriteMessage(GitObjectKind.Commit, header.Append('\n').ToString(), message, cancellationToken);
    }

    private ObjectId WriteMessage(GitObjectKind kind, string header, ReadOnlySpan<byte> message, CancellationToken token)
    {
        if (message.Contains((byte)0)) throw new ArgumentException("Git messages cannot contain NUL.", nameof(message));
        int size = HeaderEncoding.GetByteCount(header);
        if (size > (64 << 20) - message.Length) throw new NotSupportedException("Git metadata exceeds 64 MiB.");
        byte[] body = new byte[size + message.Length];
        HeaderEncoding.GetBytes(header, body);
        message.CopyTo(body.AsSpan(size));
        return WriteObject(kind, body, cancellationToken: token);
    }

    /// <summary>Commits the index and advances the current branch or detached HEAD under lock.
    /// Supplies exact author, committer and message bytes for both new commits and amendments.</summary>
    public ObjectId Commit(GitIdentity author, GitIdentity committer, ReadOnlySpan<byte> message,
        GitCommitOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new();
        using var transaction = new MetadataTransaction();
        transaction.Reserve(Path.Combine(CommonDirectory, "config"));
        var repo = WorkingCopy(false, null);
        transaction.Reserve(IndexPath);
        repo.CheckNoIntegration();
        var head = repo.RequireHead(cancellationToken);
        var previous = head.Id is { } id ? repo.ReadCommit(id, cancellationToken) : null;
        if (options.Amend && previous == null) throw new InvalidOperationException("No commit to amend.");
        var update = repo.ReadIndexForUpdate(cancellationToken, options.IncludeTracked);
        var entries = update.Entries;
        if (entries.Any(e => e.Stage != GitIndexStage.Resolved)) throw new InvalidOperationException("The index contains unresolved conflicts.");
        if (options.IncludeTracked)
        {
            entries = repo.StageFiles(entries, null, null, false, true, cancellationToken);
            transaction.Stage(IndexPath, s => update.Write(s, entries, cancellationToken),
                cancellationToken, repo.SyncIndex);
        }
        // The index is already sorted and resolved.
        var tree = repo.BuildTree(entries.Select(e => e.File).ToArray(), cancellationToken);
        IReadOnlyList<ObjectId> parents = previous == null ? [] : options.Amend ? previous.Parents : [previous.Id];
        if (!options.AllowEmpty && (parents.Count == 0 && entries.Length == 0 ||
            parents.Count == 1 && repo.ReadCommit(parents[0], cancellationToken).TreeId == tree))
            throw new InvalidOperationException("The commit would be empty.");
        var commit = repo.WriteCommit(tree, parents, author, committer, message, options.EncodingName, cancellationToken);
        string action = options.Amend ? "commit (amend)" : previous == null ? "commit (initial)" : "commit";
        string subject = repo.ReadCommit(commit, cancellationToken).Subject.Replace('\r', ' ');
        repo._refs.StageUpdates(transaction, repo, HeadUpdates(head, commit), committer,
            $"{action}: {subject}", cancellationToken, ObjectWalk.Snapshot);
        transaction.Publish(cancellationToken);
        return commit;
    }
}
