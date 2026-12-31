using System.Text;
using ChangeGraph.Storage;
using Lokad.Git;

namespace ChangeGraph.Git;

/// <summary>
/// The settings of git for this user and computer that say how files are stored (line endings), who the author is, and
/// how to reach and sign in to other repositories. Everything else in those files is left alone.
/// </summary>
/// <param name="Text">What the library is to know. The rest may hold secrets and stays in memory.</param>
internal sealed record GitSettings(string Text, string? Ignores, IReadOnlyList<GitSetting> Remote)
{
    private static GitSettings? _known;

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

        var kept = new StringBuilder();
        var remote = new List<GitSetting>();
        var ignores = Path.Combine(xdg, "git", "ignore");
        foreach (var file in files)
        {
            string[] lines;
            try { if (!File.Exists(file)) continue; lines = File.ReadAllLines(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var x in GitSetting.In(lines))
            {
                if (x is { Section: "core", Name: "excludesfile" }) ignores = x.Value.StartsWith("~/", StringComparison.Ordinal) ? Path.Combine(home, x.Value[2..]) : x.Value;
                if (x is { Section: "core", Name: "autocrlf" or "eol" or "safecrlf" } or { Section: "user", Name: "name" or "email" }) kept.Append($"[{x.Section}]\n\t{x.Name} = \"{x.Value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"\n");
                if (x is { Section: "credential" or "url" } or { Section: "core", Name: "sshcommand" } or { Section: "fetch", Name: "prune" }) remote.Add(x);
            }
        }
        return _known = new GitSettings(kept.ToString(), File.Exists(ignores) ? ignores : null, remote);
    }

    /// <summary>These settings as a file the library can read, or null when there are none.</summary>
    public string? AsFile()
    {
        if (Text.Length == 0) return null;
        var path = Path.Combine(Path.GetTempPath(), "cg-git-" + Hashing.Sha256(Environment.UserName + "\n" + Text)[..16] + ".config");
        if (!File.Exists(path) || File.ReadAllText(path) != Text) Files.Write(path, Text, durable: false);
        return path;
    }

    /// <summary>Whether the user's own list of files to ignore names a path.</summary>
    public static Func<string, bool> Rules(string? file)
    {
        if (file == null) return _ => false;
        List<(WorktreePattern Pattern, bool Not)> rules;
        try
        {
            rules = File.ReadAllLines(file).Select(l => l.TrimEnd()).Where(l => l.Length > 0 && l[0] != '#' && l != "!")
                .Select(l => l[0] == '!' ? (new WorktreePattern(l[1..], OperatingSystem.IsWindows()), true) : (new WorktreePattern(l, OperatingSystem.IsWindows()), false)).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return _ => false; }
        return path =>
        {
            // A folder that is ignored takes all that is in it along.
            for (var at = path.IndexOf('/'); ; at = path.IndexOf('/', at + 1))
            {
                var part = at < 0 ? path : path[..at];
                var rule = rules.FindLastIndex(r => r.Pattern.Matches(part, at >= 0, default));
                if (rule >= 0 && !rules[rule].Not) return true;
                if (at < 0) return false;
            }
        };
    }
}
