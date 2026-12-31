using System.IO.Enumeration;

namespace VersionControl.Git;

// The files of the folder that the index does not have and that are not ignored.
internal sealed class UntrackedScan(GitStore repo, WorktreePaths paths, Dictionary<string, GitTreeEntry> tracked, CancellationToken token)
{
    private sealed record Rule(string Prefix, WorktreePattern Pattern, bool Negate);
    private readonly HashSet<string> _directories = new(paths.Comparer);
    private readonly List<GitPath> _found = [];
    private readonly List<Rule> _rules = [];
    private int _budget = 4 << 20;

    internal List<GitPath> Files()
    {
        var directories = _directories.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var name in tracked.Keys)
        {
            token.ThrowIfCancellationRequested();
            for (int i = name.LastIndexOf('/'); i > 0; i = name.LastIndexOf('/', i - 1))
                if (!directories.Add(name.AsSpan(0, i))) break;
        }
        if (repo.Configuration.Any(e => e.Section == "core" && e.Name == "excludesfile"))
            throw new NotSupportedException("External excludes are unsupported.");
        // What the last rule says counts: the user's own come first, and those of the repository may differ.
        LoadUserRules();
        Load(Path.Combine(repo.CommonDirectory, "info", "exclude"), "");
        Walk("", 0, false);
        return _found;
    }

    private void Walk(string prefix, int depth, bool excluded)
    {
        if (depth > 512) throw new NotSupportedException("Working directory exceeds 512 levels.");
        int ruleCount = _rules.Count;
        if (!excluded) Load(paths.Full(prefix + ".gitignore"), prefix);
        // Build only repository-relative names.
        var entries = new FileSystemEnumerable<string>(paths.Full(prefix),
            (ref FileSystemEntry entry) => string.Concat(prefix, entry.FileName),
            new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false });
        // Keep the order without sorting every tracked file.
        var candidates = new List<string>();
        foreach (var name in entries)
        {
            token.ThrowIfCancellationRequested();
            if (tracked.TryGetValue(name, out var file) &&
                (file.Mode == GitFileMode.GitLink || paths.Kind(name) != DiskKind.Directory)) continue;
            string component = name[prefix.Length..];
            if (component.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            WorktreePaths.ValidateComponent(component, OperatingSystem.IsWindows());
            candidates.Add(name);
        }
        candidates.Sort(StringComparer.Ordinal);
        foreach (var name in candidates)
        {
            token.ThrowIfCancellationRequested();
            var kind = paths.Kind(name);
            if (kind == DiskKind.Missing) throw new IOException("An untracked path disappeared during the scan.");
            bool directory = kind == DiskKind.Directory;
            bool ignored = excluded || Ignored(name, directory);
            if (!directory)
            {
                if (!ignored) _found.Add(new(name));
            }
            // An ignored folder is looked into only when something in it is tracked.
            else if ((!ignored || _directories.Contains(name)) && !paths.Nested(name)) Walk(name + "/", depth + 1, ignored);
        }
        _rules.RemoveRange(ruleCount, _rules.Count - ruleCount);
    }

    private bool Ignored(string path, bool directory)
    {
        for (int i = _rules.Count - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var rule = _rules[i];
            if (rule.Pattern.Matches(path.AsSpan(rule.Prefix.Length), directory, token)) return !rule.Negate;
        }
        return false;
    }

    // Often a link to where somebody keeps their settings. One that cannot be read must not stop the work in a repository.
    private void LoadUserRules()
    {
        if (repo.UserIgnores is not { } file) return;
        try { Load(new FileInfo(file).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? file, ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or InvalidDataException) { _rules.Clear(); }
    }

    private void Load(string file, string prefix)
    {
        var info = new FileInfo(file);
        if (!info.Exists || info.LinkTarget != null) return;
        using var stream = File.OpenRead(file);
        if (stream.Length > _budget) throw new NotSupportedException("Ignore rules exceed 4 MiB.");
        byte[] bytes = new byte[stream.Length];
        _budget -= bytes.Length;
        stream.ReadExactly(bytes);
        foreach (var line in WorktreePaths.RuleLines(bytes, file))
        {
            token.ThrowIfCancellationRequested();
            if (line.Length == 0 || line[0] == '#') continue;
            int end = line.IndexOf('\0');
            if (end < 0) end = line.Length;
            while (end > 0 && line[end - 1] == ' ')
            {
                int i = end - 2;
                while (i >= 0 && line[i] == '\\') i--;
                if (((end - 2 - i) & 1) != 0) break;
                end--;
            }
            bool negate = line[0] == '!';
            if (end > (negate ? 1 : 0))
                _rules.Add(new(prefix, new WorktreePattern(line[(negate ? 1 : 0)..end], paths.IgnoreCase), negate));
        }
    }
}
