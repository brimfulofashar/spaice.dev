using System.IO.Enumeration;

namespace VersionControl.Git;

internal sealed class UntrackedScan(GitStore repo, WorktreePaths paths,
    Dictionary<string, GitTreeEntry> tracked, GitCleanOptions options, bool scanReplacements = false)
{
    internal readonly record struct Entry(GitPath Path, DiskKind Kind);
    private sealed record Rule(string Prefix, WorktreePattern Pattern, bool Negate);
    private readonly HashSet<string> _directories = new(paths.Comparer);
    private readonly List<Entry> _selected = [];
    private readonly List<Rule> _rules = [];
    private int _budget = 4 << 20;

    internal List<Entry> Entries(CancellationToken token, string? exact = null)
    {
        var directories = _directories.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var name in tracked.Keys)
        {
            token.ThrowIfCancellationRequested();
            for (int i = name.LastIndexOf('/'); i > 0; i = name.LastIndexOf('/', i - 1))
                if (!directories.Add(name.AsSpan(0, i))) break;
        }
        if (!options.IncludeIgnored)
        {
            if (repo.Configuration.Any(e => e.Section == "core" && e.Name == "excludesfile"))
                throw new NotSupportedException("External excludes are unsupported.");
            Load(Path.Combine(repo.CommonDirectory, "info", "exclude"), "", token);
        }
        Walk("", 0, false, exact, token);
        return _selected;
    }

    private bool Walk(string prefix, int depth, bool excluded, string? exact, CancellationToken token)
    {
        if (depth > 512) throw new NotSupportedException("Working directory exceeds 512 levels.");
        int ruleCount = _rules.Count;
        if (!options.IncludeIgnored && !excluded) Load(paths.Full(prefix + ".gitignore"), prefix, token);
        bool empty = true;
        // Build only repository-relative names. The index already contains
        // validated tracked paths, which can never be cleanup candidates.
        var entries = new FileSystemEnumerable<string>(paths.Full(prefix),
            (ref FileSystemEntry entry) => string.Concat(prefix, entry.FileName),
            new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false });
        if (exact != null && prefix.Length < exact.Length)
        {
            // Follow only the selected branch, preserving actual spelling and case collisions.
            int slash = exact.IndexOf('/', prefix.Length);
            string component = slash < 0 ? exact[prefix.Length..] : exact[prefix.Length..slash];
            entries.ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                entry.FileName.Equals(component, paths.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        // Preserve deletion order without sorting every tracked file.
        var candidates = new List<string>();
        foreach (var name in entries)
        {
            token.ThrowIfCancellationRequested();
            if (tracked.TryGetValue(name, out var file) &&
                (!scanReplacements || file.Mode == GitFileMode.GitLink || paths.Kind(name) != DiskKind.Directory))
            {
                empty = false;
                continue;
            }
            string component = name[prefix.Length..];
            if (component.Equals(".git", StringComparison.OrdinalIgnoreCase))
            {
                empty = false;
                continue;
            }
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
            bool ignored = excluded || !options.IncludeIgnored && Ignored(name, directory, token);
            bool parent = _directories.Contains(name);
            if (directory && (parent || options.Directories && !ignored) && !paths.Nested(name))
            {
                bool removed = Walk(name + "/", depth + 1, ignored, exact, token);
                if (removed && !parent) _selected.Add(new(new(name), kind));
                else empty = false;
            }
            else if (!directory && (!parent || scanReplacements) && !ignored) _selected.Add(new(new(name), kind));
            else empty = false;
        }
        _rules.RemoveRange(ruleCount, _rules.Count - ruleCount);
        return empty;
    }

    private bool Ignored(string path, bool directory, CancellationToken token)
    {
        for (int i = _rules.Count - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            var rule = _rules[i];
            if (rule.Pattern.Matches(path.AsSpan(rule.Prefix.Length), directory, token)) return !rule.Negate;
        }
        return false;
    }

    private void Load(string file, string prefix, CancellationToken token)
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
