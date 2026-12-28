using Lokad.Git;

namespace ChangeGraph.Git;

/// <summary>What .gitattributes says about files that only cg wants to know.</summary>
public static class Attributes
{
    /// <summary>samples/** -cg-map: these files are part of the repository, but not of the code that is mapped.</summary>
    public const string Map = "cg-map";

    /// <summary>
    /// The files without those for which an attribute is switched off. The last line that fits a file counts, and one in a
    /// folder nearer to it before one further up. A line for a folder counts for all that is in it.
    /// </summary>
    public static IReadOnlyDictionary<string, string> With(string attribute, GitFiles files)
    {
        const string name = ".gitattributes";
        var rules = new List<(string Folder, WorktreePattern Pattern, bool On)>();
        foreach (var path in files.Keys.Where(p => p == name || p.EndsWith("/" + name, StringComparison.Ordinal)).OrderBy(p => p.Count(c => c == '/')))
            foreach (var line in files[path].TrimStart('\uFEFF').Split('\n'))
                if (Read(line.Trim(), attribute) is var (pattern, on))
                {
                    try { rules.Add((path[..^name.Length], new WorktreePattern(pattern, OperatingSystem.IsWindows()), on)); }
                    catch (Exception e) when (e is NotSupportedException or ArgumentException or InvalidDataException) { }
                }
        if (rules.Count == 0) return files;
        var kept = new GitFiles();
        foreach (var (path, file) in files.Entries)
            if (rules.FindLastIndex(r => path.StartsWith(r.Folder, StringComparison.Ordinal) && Fits(r.Pattern, path[r.Folder.Length..])) is >= 0 and var k && !rules[k].On) continue;
            else kept.Set(path, file);
        return kept;
    }

    private static bool Fits(WorktreePattern pattern, string path)
    {
        for (var at = path.IndexOf('/'); at >= 0; at = path.IndexOf('/', at + 1)) if (pattern.Matches(path.AsSpan(0, at), true, default)) return true;
        return pattern.Matches(path, false, default);
    }

    /// <summary>The pattern of a line that sets the attribute one way or the other.</summary>
    private static (string Pattern, bool On)? Read(string line, string attribute)
    {
        if (line.Length == 0 || line[0] == '#') return null;
        var end = line[0] == '"' ? line.IndexOf('"', 1) + 1 : line.IndexOfAny(new[] { ' ', '\t' });
        if (end <= 0) return null;
        bool? on = null;
        foreach (var word in line[end..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            if (word == attribute || word == "!" + attribute || word == attribute + "=true") on = true;
            else if (word == "-" + attribute || word == attribute + "=false") on = false;
        return on is { } said ? (line[..end].Trim('"'), said) : null;
    }
}
