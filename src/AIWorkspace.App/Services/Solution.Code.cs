using System.Text;
using ChangeGraph.Git;
using ChangeGraph.Resolve;
using ChangeGraph.Syntax;

namespace AIWorkspace.App.Services;

/// <summary>What is known of a solution's code without an agent reading it: its files, the types each declares, and which file uses which.</summary>
public sealed class ProjectCode
{
    /// <summary>Every file, sorted.</summary>
    public required List<string> Files { get; init; }

    /// <summary>The types each file declares, for those that declare any.</summary>
    public Dictionary<string, List<string>> Declares { get; init; } = [];

    /// <summary>The files whose code uses another file's, as ChangeGraph reads it: only the uses it is sure of.</summary>
    public HashSet<(string From, string To)> Uses { get; init; } = [];

    /// <summary>
    /// The files by folder, with the types they declare, for an agent to go by instead of listing and opening them. Too
    /// long for <paramref name="room"/> characters, it is given without the types, and then with only how many files each folder has.
    /// </summary>
    public string Outline(int room)
    {
        foreach (var detail in (int[])[2, 1, 0])
        {
            var sb = new StringBuilder();
            foreach (var folder in Files.GroupBy(f => f.LastIndexOf('/') is var i and > 0 ? f[..(i + 1)] : "").OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                sb.Append("- ").Append(folder.Key.Length > 0 ? folder.Key : "(top folder)").Append(": ");
                sb.AppendLine(detail == 0 ? WorkspaceStore.Plural(folder.Count(), "file") : string.Join(", ", folder.Select(f => Name(f, detail == 2))));
                if (sb.Length > room) break;
            }
            if (sb.Length <= room) return sb.ToString();
            if (detail == 0) return sb.ToString()[..room] + "\n- … and more folders: list them if you need to.\n";
        }
        return "";

        string Name(string file, bool types)
        {
            var name = WorkspaceStore.FileName(file);
            // A type named after its file says nothing more.
            var other = types && Declares.TryGetValue(file, out var all) ? all.Where(t => !name.StartsWith(t + ".", StringComparison.Ordinal)).ToList() : [];
            return other.Count == 0 ? name : $"{name} ({string.Join(", ", other.Take(8))}{(other.Count > 8 ? ", …" : "")})";
        }
    }
}

/// <summary>Reading a solution's code as a whole, apart from ChangeGraph's record of it: on any thread, without holding anything up.</summary>
public sealed partial class Solution
{
    /// <summary>With more files than this, what they declare and use isn't worked out: that takes too long to wait for.</summary>
    private const int MostToMap = 6_000;

    /// <summary>
    /// Reads a folder's code: at a commit, or, where there is none given, as its trunk (or the commit checked out) has it,
    /// or the files as they are in a folder without a git repository.
    /// </summary>
    public static ProjectCode ReadCode(string folder, string? commit = null)
    {
        var git = OwnGit(folder);
        commit ??= git is null ? null : TrunkOf(git) is { } trunk ? git.Branches()[trunk] : git.HeadCommit;
        IEnumerable<KeyValuePair<string, string>> texts;
        List<string> files;
        if (git is not null && commit is not null)
        {
            var at = git.FilesOf(commit);
            files = at.Entries.Where(e => e.Value.Mode != GitFiles.Repository).Select(e => e.Key).ToList();
            if (files.Count <= MostToMap) at.ReadAll();
            texts = files.Select(f => KeyValuePair.Create(f, at[f]));
        }
        else
        {
            files = OnDisk(folder);
            texts = files.Select(f => KeyValuePair.Create(f, TextOnDisk(Path.Combine(folder, f))));
        }
        files.Sort(StringComparer.Ordinal);
        if (files.Count == 0 || files.Count > MostToMap) return new ProjectCode { Files = files };
        var map = CodeMap.Of(texts.Where(t => t.Value.Length > 0 && !IsBinary(t.Value)).ToList(), LanguageRegistry.Default);
        return new ProjectCode
        {
            Files = files,
            Declares = map.Symbols.Where(s => s.Role == Role.Type && s.Owner is null && s.Name.Length > 0).GroupBy(s => s.File, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Line).Select(s => s.Name).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal),
            Uses = map.Links.Where(l => l.Sure && l.FromFile != l.To.File && l.To.File.Length > 0).Select(l => (l.FromFile, l.To.File)).ToHashSet(),
        };
    }

    /// <summary>Folders that hold what tools make or fetch, not a solution's own files.</summary>
    private static readonly HashSet<string> NotOwn = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "node_modules", "dist", "packages" };

    private static List<string> OnDisk(string folder)
    {
        var found = new List<string>();
        void Look(string at)
        {
            try
            {
                found.AddRange(Directory.EnumerateFiles(at).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')));
                foreach (var d in Directory.EnumerateDirectories(at).Where(d => Path.GetFileName(d) is var name && !name.StartsWith('.') && !NotOwn.Contains(name))) Look(d);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a folder that can't be read is left out */ }
        }
        if (Directory.Exists(folder)) Look(folder);
        return found;
    }

    private static string TextOnDisk(string file)
    {
        try
        {
            if (new FileInfo(file).Length > 4 << 20) return "";
            var text = File.ReadAllText(file);
            return text.Contains('\0') ? "" : text;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> _filesAt = new();

    /// <summary>The files of the original code: what every feature starts with.</summary>
    public List<string> StartFiles()
        => _filesAt.GetOrAdd(StartCommit(), commit => Cached("filesAt:" + commit, r => r.Git.FilesOf(commit).Entries.Where(e => e.Value.Mode != GitFiles.Repository).Select(e => e.Key).ToList()));

    /// <summary>The files a feature's own work made, changed or deleted.</summary>
    public Dictionary<string, string> OwnFiles(string feature)
        => Cached("own:" + feature, _ => Feature(feature) is { Changes.Count: > 0 } f ? ActsOf(f.Changes.Select(ChangeById).OfType<ChangeGraph.Model.Change>().Where(c => c.Origin == feature)) : []);

    /// <summary>Writes the original code (or, with <paramref name="trunk"/>, the trunk as it is now) into an empty folder, for an agent to read while the project's folder holds a feature.</summary>
    public void ExportStart(string folder, bool trunk)
    {
        var commit = StartCommit(trunk);
        // Beside the folder, not in it, where the agent would take it for one of the solution's files.
        var mark = folder + ".commit";
        if (Directory.Exists(folder) && File.Exists(mark) && File.ReadAllText(mark) == commit) return;
        Directory.CreateDirectory(Path.GetDirectoryName(mark)!);
        File.Delete(mark);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        // Through a git of its own: writing thousands of files must not hold up what the window reads.
        (OwnGit(Folder) ?? _repo.Git).Export(commit, folder);
        File.WriteAllText(mark, commit);
    }
}
