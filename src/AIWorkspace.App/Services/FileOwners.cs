namespace AIWorkspace.App.Services;

/// <summary>
/// Which feature each file mainly belongs to. A feature lists files and folders ("src/Shop/"): a file belongs to the
/// feature that names it, or else the closest folder above it. It only says where to look: the code stays in the
/// original code, which every feature starts with, and a feature's branch still holds only its own work.
/// </summary>
public static class FileOwners
{
    /// <summary>A file or folder as an agent or a person may write it, as it is kept; null for nothing, or everything.</summary>
    public static string? Clean(string? path)
    {
        path = (path ?? "").Trim().Trim('`', '"').Replace('\\', '/');
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        // "src/Shop/**" and "src/Shop/*" are ways to say the folder.
        path = path.TrimStart('/').TrimEnd('*');
        while (path.EndsWith("//", StringComparison.Ordinal) || path.EndsWith("/*/", StringComparison.Ordinal)) path = path[..^1].TrimEnd('*');
        return path is "" or "." or "/" or ".." || path.Contains('*') ? null : path;
    }

    /// <summary>The feature of each file that has one.</summary>
    /// <param name="files">The files there are.</param>
    /// <param name="owned">Each feature's files and folders. Where two name the same, the first has it.</param>
    public static Dictionary<string, string> Of(IEnumerable<string> files, IEnumerable<(string Feature, IReadOnlyList<string> Paths)> owned)
    {
        var by = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (feature, paths) in owned)
            foreach (var path in paths) by.TryAdd(path.TrimEnd('/'), feature);
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        if (by.Count == 0) return found;
        foreach (var file in files)
            for (var at = file; at.Length > 0; at = at.LastIndexOf('/') is var i and > 0 ? at[..i] : "")
                if (by.TryGetValue(at, out var feature)) { found[file] = feature; break; }
        return found;
    }

    /// <summary>The features whose files use another's, from the files that use each other. What a feature is in doesn't count: it builds on that anyway.</summary>
    public static Dictionary<string, HashSet<string>> Links(IReadOnlyDictionary<string, string> owners, IEnumerable<(string From, string To)> uses)
    {
        var links = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (from, to) in uses)
        {
            if (!owners.TryGetValue(from, out var a) || !owners.TryGetValue(to, out var b) || !WorkspaceStore.Usable(a, b)) continue;
            // That a feature uses the parts it is made of goes without saying.
            if (b.StartsWith(a + "/", StringComparison.Ordinal)) continue;
            if (!links.TryGetValue(a, out var used)) links[a] = used = new(StringComparer.Ordinal);
            used.Add(b);
        }
        return links;
    }
}
