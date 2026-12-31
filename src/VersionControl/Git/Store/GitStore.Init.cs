using System.Text;

namespace VersionControl.Git;

/// <summary>On-disk format used for references and their logs.</summary>
internal enum GitReferenceStorage
{
    /// <summary>Loose refs, packed-refs and separate reflog files.</summary>
    Files,
    /// <summary>Immutable reftable files published through tables.list.</summary>
    Reftable
}

internal sealed partial class GitStore
{
    /// <summary>Creates a new repository. The metadata directory must be absent or empty.
    /// Existing working files are preserved. No templates, hooks or user configuration are read.</summary>
    /// <param name="bare">Without files: the metadata is right in the folder.</param>
    public static GitStore Init(string path, bool bare)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var directory = bare ? root : Path.Combine(root, ".git");
        if (!bare && File.Exists(Path.Combine(root, "HEAD")) &&
            Directory.Exists(Path.Combine(root, "objects")) && Directory.Exists(Path.Combine(root, "refs")))
            throw new IOException("Cannot initialize a working tree inside a bare repository.");
        EnsureDirectory(directory);
        using var config = new GitLockFile(Path.Combine(directory, "config"));
        if (Directory.EnumerateFileSystemEntries(directory).Any(entry => Path.GetFileName(entry) != "config.lock"))
            throw new IOException("Repository metadata directory is not empty.");

        using var pointer = new GitLockFile(Path.Combine(directory, "HEAD"));
        string settings = "[core]\n\trepositoryformatversion = 0\n" +
            (OperatingSystem.IsWindows() ? "\tfilemode = false\n" : "\tfilemode = true\n") +
            (bare ? "\tbare = true\n" : "\tbare = false\n\tlogallrefupdates = true\n");
        config.Content.Write(Encoding.UTF8.GetBytes(settings));
        pointer.Content.Write("ref: refs/heads/main\n"u8);
        config.Prepare();
        pointer.Prepare();
        foreach (var name in new[] { "objects", "objects/pack", "objects/info", "refs", "refs/heads", "refs/tags" })
            EnsureDirectory(Path.Combine(directory, name));

        // HEAD makes the repository discoverable. Publish it last.
        config.Commit(overwrite: false);
        pointer.Commit(overwrite: false);
        return Open(root);
    }

    internal static void EnsureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new NotSupportedException("Repository writes through filesystem links are unsupported.");
    }
}
