using System.Globalization;

namespace VersionControl.Git;

internal sealed class RepositoryLayout
{
    internal string GitDirectory { get; }
    internal string CommonDirectory { get; }
    internal string? WorkingDirectory { get; }
    internal bool IsBare { get; }
    internal GitObjectFormat Format { get; }
    internal GitReferenceStorage ReferenceStorage { get; }
    private volatile IReadOnlyList<GitConfigEntry> _configuration;
    internal IReadOnlyList<GitConfigEntry> Configuration => _configuration;
    private readonly RepositoryOptions? _options;
    // Neither index nor reference is in Git's default fsync set. The
    // "added" group includes "committed", which includes references.
    internal (bool Index, bool References) MetadataFsync
    {
        get
        {
            var setting = Configuration.LastOrDefault(e =>
                e.Section == "core" && e.Subsection == null && e.Name == "fsync");
            if (setting?.Value == null) return default;
            bool index = false, references = false;
            foreach (var name in setting.Value.Split(',', StringSplitOptions.TrimEntries))
            {
                if (name is "all" or "added") return (true, true);
                if (name == "index") index = true;
                if (name is "reference" or "committed") references = true;
            }
            return (index, references);
        }
    }

    internal bool FullVerification => _options?.FullVerification == true;
    internal bool VerifyWorktreeContent => FullVerification || _options?.VerifyWorktreeContent == true;

    internal static RepositoryLayout Open(string path, RepositoryOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var start = new DirectoryInfo(path);
        for (var directory = start; directory != null; directory = directory.Parent)
        {
            var dotGit = Path.Combine(directory.FullName, ".git");
            var attributes = new FileInfo(dotGit).Attributes;
            if (attributes != (FileAttributes)(-1))
            {
                if ((attributes & FileAttributes.Directory) != 0)
                    return new RepositoryLayout(dotGit, directory.FullName, options);
                return FromGitFile(dotGit, options);
            }

            if (!File.Exists(Path.Combine(directory.FullName, "HEAD")))
            {
                // A found .git or HEAD already establishes that path is a
                // directory. Check for a gitfile or a missing starting path
                // only before falling back to parent discovery.
                if (directory == start && !start.Exists)
                {
                    if (File.Exists(path)) return FromGitFile(path, options);
                    throw new DirectoryNotFoundException("Repository directory does not exist.");
                }
                continue;
            }
            bool objects = Directory.Exists(Path.Combine(directory.FullName, "objects"));
            if (!objects && !File.Exists(Path.Combine(directory.FullName, "commondir"))) continue;
            var worktree = directory.Name == ".git" ? directory.Parent?.FullName : null;
            return new RepositoryLayout(directory.FullName, worktree, options, discovered: objects);
        }
        throw new DirectoryNotFoundException("No Git repository found.");
    }

    private static RepositoryLayout FromGitFile(string file, RepositoryOptions? options) =>
        new(ReadGitFile(file), Path.GetDirectoryName(file), options);

    internal static string ReadGitFile(string file) =>
        MetadataFile.ReadPath(file, "gitdir: ") ?? throw new InvalidDataException("Missing gitfile.");

    internal RepositoryLayout PreviewConfig(string stagedConfig)
    {
        var next = new RepositoryLayout(GitDirectory, WorkingDirectory, _options, stagedConfig: stagedConfig);
        if (next.CommonDirectory != CommonDirectory || next.Format != Format ||
            next.ReferenceStorage != ReferenceStorage || next.IsBare != IsBare ||
            next.WorkingDirectory != WorkingDirectory)
            throw new InvalidOperationException("Repository layout changed during configuration editing.");
        return next;
    }

    internal void PublishConfig(Action publish, RepositoryLayout next)
    {
        // A second writer can acquire config.lock immediately after the
        // rename. Keep the two in-process snapshots in publication order.
        lock (this)
        {
            publish();
            _configuration = next.Configuration;
        }
    }

    private RepositoryLayout(string gitDirectory, string? worktree, RepositoryOptions? options, bool discovered = false,
        string? stagedConfig = null)
    {
        GitDirectory = gitDirectory;
        var commonFile = Path.Combine(gitDirectory, "commondir");
        var common = new FileInfo(commonFile).Attributes == (FileAttributes)(-1)
            ? null : MetadataFile.ReadPath(commonFile);
        CommonDirectory = common ?? gitDirectory;
        if (!discovered && !File.Exists(Path.Combine(gitDirectory, "HEAD")))
            throw new InvalidDataException("Missing repository HEAD.");

        var config = new GitConfigReader(options?.FollowConfigIncludes == true);
        _options = options;
        if (options?.GlobalConfigPath is { } global)
        {
            _options = new RepositoryOptions
            {
                GlobalConfigPath = Path.GetFullPath(global),
                FollowConfigIncludes = options.FollowConfigIncludes,
                FullVerification = options.FullVerification,
                VerifyWorktreeContent = options.VerifyWorktreeContent
            };
            config.Read(_options.GlobalConfigPath);
        }
        var local = config.Read(stagedConfig ?? Path.Combine(CommonDirectory, "config"));
        Format = ReadFormat(local, out var worktreeConfig, out var storage);
        ReferenceStorage = storage;
        bool checkObjects = !discovered || common is not null;
        if ((checkObjects && !Directory.Exists(Path.Combine(CommonDirectory, "objects"))) ||
            !Directory.Exists(Path.Combine(CommonDirectory, "refs")))
            throw new InvalidDataException("Missing repository storage directory.");

        if (worktreeConfig)
            local.AddRange(config.Read(Path.Combine(gitDirectory, "config.worktree")));
        _configuration = config.Entries;
        if (local.Any(entry => entry is { Section: "remote", Name: "promisor" } && Boolean(entry.Value)))
            throw new NotSupportedException("Promisor remotes are unsupported.");

        // A linked worktree may share storage with a bare repository. Its common
        // core.bare and core.worktree are ignored unless worktreeConfig is enabled.
        if (common is not null)
        {
            if (worktree is null && MetadataFile.ReadPath(Path.Combine(gitDirectory, "gitdir")) is { } gitFile)
                worktree = Path.GetDirectoryName(gitFile);
            if (!worktreeConfig)
            {
                WorkingDirectory = worktree;
                return;
            }
        }
        if (Core(local, "worktree") is { } configured)
        {
            if (string.IsNullOrEmpty(configured.Value))
                throw new InvalidDataException("Invalid worktree path.");
            worktree = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured.Value, gitDirectory));
        }
        IsBare = Core(local, "bare") is { } bare ? Boolean(bare.Value) : worktree is null;
        WorkingDirectory = IsBare ? null : worktree;
    }

    private static GitConfigEntry? Core(List<GitConfigEntry> config, string name) =>
        config.FindLast(e => e.Section == "core" && e.Subsection is null && e.Name == name);

    internal static bool Boolean(string? value) => value?.ToLowerInvariant() switch
    {
        null or "true" or "yes" or "on" => true,
        "" or "false" or "no" or "off" => false,
        _ when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n != 0,
        _ => throw new InvalidDataException("Expected a boolean setting.")
    };

    private static GitObjectFormat ReadFormat(List<GitConfigEntry> local, out bool worktreeConfig,
        out GitReferenceStorage storage)
    {
        var version = 0;
        if (Core(local, "repositoryformatversion") is { } entry &&
            !int.TryParse(entry.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out version))
            throw new InvalidDataException("Invalid repository format version.");
        if (version is not (0 or 1))
            throw new NotSupportedException("Unsupported repository format version.");

        storage = GitReferenceStorage.Files;
        worktreeConfig = false;
        var format = GitObjectFormat.Sha1;
        foreach (var e in local)
        {
            if (e.Section != "extensions")
                continue;
            if (e.Subsection is not null)
                throw new NotSupportedException("Unsupported repository extension subsection.");
            switch (e.Name)
            {
                case "noop":
                    break;
                case "preciousobjects":
                    _ = Boolean(e.Value);
                    break;
                case "worktreeconfig":
                    worktreeConfig = Boolean(e.Value);
                    break;
                case "partialclone":
                    throw new NotSupportedException("Partial clones are unsupported.");
                case "objectformat" when version == 1:
                    format = e.Value switch
                    {
                        "sha1" => GitObjectFormat.Sha1,
                        "sha256" => GitObjectFormat.Sha256,
                        _ => throw new NotSupportedException("Unsupported object format.")
                    };
                    break;
                case "relativeworktrees" when version == 1:
                    _ = Boolean(e.Value);
                    break;
                case "refstorage" when version == 1:
                    storage = e.Value switch
                    {
                        "files" => GitReferenceStorage.Files,
                        "reftable" => GitReferenceStorage.Reftable,
                        _ => throw new NotSupportedException("Unsupported reference storage format.")
                    };
                    break;
                case "noop-v1" when version == 1:
                case "objectstorage" when version == 1 && e.Value == "files":
                    break;
                default:
                    if (version == 1 || e.Name is "objectformat" or "refstorage" or "objectstorage"
                        or "compatobjectformat" or "noop-v1" or "relativeworktrees")
                        throw new NotSupportedException("Unsupported repository extension or value.");
                    // Unknown extensions have no effect in a format-0 repository.
                    break;
            }
        }
        return format;
    }
}
