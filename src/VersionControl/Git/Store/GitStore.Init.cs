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

/// <summary>Storage and initial branch for a new repository.</summary>
internal sealed class RepositoryInitOptions
{
    /// <summary>Create repository metadata directly in the target directory without a worktree.</summary>
    public bool Bare { get; init; }

    /// <summary>Object hash algorithm. Defaults to SHA-1.</summary>
    public GitObjectFormat Format { get; init; } = GitObjectFormat.Sha1;

    /// <summary>Reference storage. Defaults to loose and packed files.</summary>
    public GitReferenceStorage ReferenceStorage { get; init; }

    /// <summary>Short name of the initial unborn branch. Defaults to main.</summary>
    public string InitialBranch { get; init; } = "main";
}

internal sealed partial class GitStore
{
    /// <summary>Creates a new repository. The metadata directory must be absent or empty.
    /// Existing working files are preserved. No templates, hooks or user configuration are read.</summary>
    public static GitStore Init(string path, RepositoryInitOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        options ??= new RepositoryInitOptions();
        if (options.Format is not (GitObjectFormat.Sha1 or GitObjectFormat.Sha256))
            throw new ArgumentOutOfRangeException(nameof(options), "Unknown object format.");
        if (!Enum.IsDefined(options.ReferenceStorage)) throw new ArgumentOutOfRangeException(nameof(options));
        bool reftable = options.ReferenceStorage == GitReferenceStorage.Reftable;
        bool version1 = reftable || options.Format == GitObjectFormat.Sha256;
        var branch = options.InitialBranch;
        if (string.IsNullOrEmpty(branch) || branch == "HEAD" || branch.StartsWith('-') ||
            !RefName.IsValid("refs/heads/" + branch))
            throw new ArgumentException("Expected a valid initial branch name.", nameof(options));
        byte[] head = new UTF8Encoding(false, true).GetBytes($"ref: refs/heads/{branch}\n");

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var directory = options.Bare ? root : Path.Combine(root, ".git");
        if (!options.Bare && File.Exists(Path.Combine(root, "HEAD")) &&
            Directory.Exists(Path.Combine(root, "objects")) && Directory.Exists(Path.Combine(root, "refs")))
            throw new IOException("Cannot initialize a working tree inside a bare repository.");
        EnsureDirectory(directory);
        using var config = new GitLockFile(Path.Combine(directory, "config"));
        if (Directory.EnumerateFileSystemEntries(directory).Any(entry => Path.GetFileName(entry) != "config.lock"))
            throw new IOException("Repository metadata directory is not empty.");

        using var pointer = new GitLockFile(Path.Combine(directory, "HEAD"));
        string settings = "[core]\n" +
            (version1 ? "\trepositoryformatversion = 1\n" : "\trepositoryformatversion = 0\n") +
            (OperatingSystem.IsWindows() ? "\tfilemode = false\n" : "\tfilemode = true\n") +
            (options.Bare ? "\tbare = true\n" : "\tbare = false\n\tlogallrefupdates = true\n") +
            (version1 ? "[extensions]\n" : "") +
            (options.Format == GitObjectFormat.Sha256 ? "\tobjectformat = sha256\n" : "") +
            (reftable ? "\trefstorage = reftable\n" : "");
        config.Content.Write(Encoding.UTF8.GetBytes(settings));
        pointer.Content.Write(reftable ? "ref: refs/heads/.invalid\n"u8 : head);
        config.Prepare();
        pointer.Prepare();
        foreach (var name in new[] { "objects", "objects/pack", "objects/info", "refs" })
            EnsureDirectory(Path.Combine(directory, name));
        if (reftable)
        {
            using var sentinel = new GitLockFile(Path.Combine(directory, "refs", "heads"));
            sentinel.Content.Write("this repository uses the reftable format\n"u8);
            sentinel.Commit(overwrite: false);
            ReftableStack.Initialize(directory, options.Format, branch);
        }
        else
        {
            EnsureDirectory(Path.Combine(directory, "refs", "heads"));
            EnsureDirectory(Path.Combine(directory, "refs", "tags"));
        }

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
