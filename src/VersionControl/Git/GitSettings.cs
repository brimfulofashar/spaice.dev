namespace VersionControl.Git;

/// <summary>
/// The settings of git for this user and computer that say how files are stored (line endings), who the author is, and
/// how to reach and sign in to other repositories. Everything else in those files is left alone.
/// </summary>
/// <param name="Entries">Of the computer and then of the user. They may hold secrets, and stay in memory.</param>
/// <param name="Ignores">The user's own list of files to ignore, which may not be there.</param>
internal sealed record GitSettings(IReadOnlyList<GitConfigEntry> Entries, string? Ignores)
{
    private static GitSettings? _known;

    /// <summary>For a server, which works for nobody in particular.</summary>
    public static readonly GitSettings None = new([], null);

    public static GitSettings Read()
    {
        if (_known != null) return _known;
        var home = Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } own ? own : Path.Combine(home, ".config");
        var files = new List<string>();
        if (Environment.GetEnvironmentVariable("GIT_CONFIG_NOSYSTEM") is not { Length: > 0 })
        {
            if (Environment.GetEnvironmentVariable("GIT_CONFIG_SYSTEM") is { Length: > 0 } system) files.Add(system);
            else if (OperatingSystem.IsWindows())
            {
                files.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Git", "config"));
                foreach (var programs in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") })
                    files.Add(Path.Combine(programs, "Git", "etc", "gitconfig"));
            }
            else files.AddRange(new[] { "/etc/gitconfig", "/usr/local/etc/gitconfig", "/opt/homebrew/etc/gitconfig" });
        }
        if (Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL") is { Length: > 0 } global) files.Add(global);
        else files.AddRange(new[] { Path.Combine(xdg, "git", "config"), Path.Combine(home, ".gitconfig") });

        var found = new List<GitConfigEntry>();
        foreach (var file in files)
            try { if (File.Exists(file)) GitConfigReader.Parse(File.ReadAllText(file), found); }
            // What stands before a mistake counts: it must not stop the work in a repository.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { }

        var ignores = found.LastOrDefault(x => x is { Section: "core", Name: "excludesfile" })?.Value ?? Path.Combine(xdg, "git", "ignore");
        if (ignores.StartsWith("~/", StringComparison.Ordinal)) ignores = Path.Combine(home, ignores[2..]);
        return _known = new GitSettings(found.Where(IsOurs).ToList(), ignores);
    }

    private static bool IsOurs(GitConfigEntry x)
        => x is { Section: "core", Name: "autocrlf" or "eol" or "safecrlf" or "sshcommand" } or { Section: "user", Name: "name" or "email" } or { Section: "credential" or "url" } or { Section: "fetch", Name: "prune" };
}
