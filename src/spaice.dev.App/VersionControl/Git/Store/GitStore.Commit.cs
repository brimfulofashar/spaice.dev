using System.Security.Cryptography;
using System.Text;

namespace VersionControl.Git;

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
        VisitObjects([root], ObjectWalk.Snapshot, cancellationToken, verified);
        return root;

        ObjectId WriteNewTree(ReadOnlySpan<byte> folder, ReadOnlySpan<byte> body)
        {
            var id = GitObject.HashPayload(Format, GitObjectKind.Tree, body);
            return verified?.GetValueOrDefault(id) == GitObjectKind.Tree || cursor.Contains(id, cancellationToken, _loose) ? id
                : WriteObject(GitObjectKind.Tree, body, id, cancellationToken);
        }
    }

    /// <summary>Puts files together to folders, the innermost first.</summary>
    /// <param name="files">In the order of their paths.</param>
    /// <param name="keep">Gets a folder's path, with a slash at its end, and what git writes for it, and returns the name of that.</param>
    internal ObjectId BuildTree(GitTreeEntry[] files, CancellationToken cancellationToken,
        Func<ReadOnlySpan<byte>, ReadOnlySpan<byte>, ObjectId> keep)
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
            return keep(prefix, body.GetBuffer().AsSpan(0, (int)body.Length));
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
        var known = VisitObjects([ReadCommit(knownCommit, cancellationToken).TreeId], ObjectWalk.Names, cancellationToken);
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
        GitIdentity committer, ReadOnlySpan<byte> message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parents);
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(committer);
        cancellationToken.ThrowIfCancellationRequested();
        CheckSigning("commit");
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
        header.Append('\n');
        if (message.Contains((byte)0)) throw new ArgumentException("Git messages cannot contain NUL.", nameof(message));
        int size = HeaderEncoding.GetByteCount(header.ToString());
        if (size > (64 << 20) - message.Length) throw new NotSupportedException("Git metadata exceeds 64 MiB.");
        byte[] body = new byte[size + message.Length];
        HeaderEncoding.GetBytes(header.ToString(), body);
        message.CopyTo(body.AsSpan(size));
        return WriteObject(GitObjectKind.Commit, body, cancellationToken: cancellationToken);
    }
}
