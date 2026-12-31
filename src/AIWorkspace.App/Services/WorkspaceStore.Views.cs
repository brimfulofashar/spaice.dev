using AIWorkspace.App.Model;
using ChangeGraph.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>A file a task created (A), edited (M) or deleted (D).</summary>
/// <param name="Task">The task (or sub-task) whose changes made it; the editing task for edits not recorded yet.</param>
/// <param name="Time">When it was recorded, or now for edits not recorded yet.</param>
/// <param name="Pending">Changed by edits that are not recorded yet.</param>
public sealed record FileRow(string Path, string Act, string Task, long Time, bool Pending);

/// <summary>What the Changes blade lists for the picked task.</summary>
/// <param name="Rows">One row per file the task and its sub-tasks changed, in the period.</param>
/// <param name="Hidden">Files left out because their changes are outside the period.</param>
public sealed record ChangesView(List<FileRow> Rows, int Hidden, HashSet<string> SubTasks);

/// <summary>
/// One entry of History: a recording that changed the file (its id is the ChangeGraph group: all the changes one task
/// recorded when it was done), or "pending" for the edits not recorded yet.
/// </summary>
/// <param name="Title">The task's title, or the recording's intent when no task here made it.</param>
/// <param name="Feature">The feature it was recorded in.</param>
public sealed record FileVersion(string Id, string Act, long Time, string? Task, string Title, string? Feature);

/// <summary>The picked file's History and the pair of versions the diff compares.</summary>
public sealed record HistoryView(List<FileVersion> Shown, int Hidden, int Selected, int Compared, HashSet<string> SubTasks)
{
    public FileVersion Sel => Shown[Selected];
    public FileVersion? Old => Compared >= 0 ? Shown[Compared] : null;
}

public sealed partial class WorkspaceStore
{
    /// <summary>
    /// Reads from a repository for the blades: when it can't be read (its .cg folder changed under the app, or a
    /// file is locked), the blade shows nothing rather than failing.
    /// </summary>
    private static T Safely<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception e) when (e is CgException or IOException or UnauthorizedAccessException) { return fallback; }
    }

    /// <summary>The files a task and its sub-tasks changed: recorded, and not recorded yet.</summary>
    private List<FileRow> FilesOf(WorkTask t) => Safely(() => ReadFilesOf(t), []);

    private List<FileRow> ReadFilesOf(WorkTask t)
    {
        var rows = new Dictionary<string, FileRow>(StringComparer.Ordinal);
        if (Sol(ProjectOf(t)) is not { } s) return [];
        foreach (var x in TaskSubtree(t.Id).Select(Task).OfType<WorkTask>())
            foreach (var r in x.Recordings)
                foreach (var (path, act) in s.ActsOf(s.Group(r.Group)))
                    rows[path] = new FileRow(path, rows.TryGetValue(path, out var was) && was.Act == "A" && act != "D" ? "A" : act, x.Id, r.Time, false);
        foreach (var (x, folder) in EditsOf(t))
            foreach (var (path, act) in folder.PendingActs())
                if (!(rows.TryGetValue(path, out var was) && was.Pending))
                    rows[path] = new FileRow(path, was is { Act: "A" } && act != "D" ? "A" : act, x.Id, Now, true);
        return rows.Values.OrderBy(r => r.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>The files of the task's feature, with the files its edits not recorded yet created.</summary>
    public HashSet<string> SolutionFiles(WorkTask t) => Safely(() => ReadSolutionFiles(t), []);

    private HashSet<string> ReadSolutionFiles(WorkTask t)
    {
        if (Sol(ProjectOf(t)) is not { } s) return [];
        var files = s.FilesOf(FeatureOf(t)).ToHashSet(StringComparer.Ordinal);
        foreach (var (_, folder) in EditsOf(t))
            foreach (var (path, act) in folder.PendingActs()) if (act == "A") files.Add(path);
        return files;
    }

    public ChangesView? Changes()
    {
        if (Task(U.Task) is not { } t) return null;
        var all = FilesOf(t);
        var shown = all.Where(r => r.Pending || InPeriod(r.Time)).ToList();
        return new ChangesView(shown, all.Count - shown.Count, TaskSubtree(t.Id).ToHashSet());
    }

    /// <summary>A file before and after everything a task did to it (its recordings, then its edits not recorded yet).</summary>
    public (string? Before, string? After) TaskTexts(WorkTask t, string path) => Safely(() => ReadTaskTexts(t, path), (null, null));

    private (string? Before, string? After) ReadTaskTexts(WorkTask t, string path)
    {
        if (Sol(ProjectOf(t)) is not { } s) return (null, null);
        var recorded = RecordedChanges(t).Where(c => s.PathsOf(c).Contains(path)).OrderBy(c => c.Time).ToList();
        var pending = PendingIn(t, path)?.Folder;
        string? before = recorded.Count > 0 ? s.TextAt(s.SetAt(recorded[0], including: false), path)
            : pending?.BaseText(path);
        string? after = pending is not null ? pending.DiskText(path)
            : recorded.Count > 0 ? s.TextAt(s.SetAt(recorded[^1], including: true), path) : null;
        return (before, after);
    }

    /// <summary>For a binary file, what the task did to it, in place of line counts; null for a text file.</summary>
    public string? BinaryNoteOf(FileRow row)
        => Task(U.Task) is { } t && TaskTexts(t, row.Path) is var (before, after) ? BinaryNote(before, after, row.Path) : null;

    /// <summary>Lines a task added and removed in a file.</summary>
    public (int Added, int Removed) StatOf(FileRow row)
        => Task(U.Task) is { } t ? LineStat(TaskTexts(t, row.Path).Before, TaskTexts(t, row.Path).After) : (0, 0);

    /// <summary>
    /// History of the picked file: its edits not recorded yet, then every recording that changed it, by any task in any
    /// feature, newest first. Each is compared with the file as the recording before it left it.
    /// </summary>
    public HistoryView? History() => Safely(ReadHistory, null);

    private HistoryView? ReadHistory()
    {
        // With no task picked, a file of the picked feature: its history is the same, whoever looks.
        var t = Task(U.Task);
        if (U.File is not { } path || t is null && Node(U.Node) is null || Sol(t is null ? U.Project : ProjectOf(t)) is not { } s) return null;
        var subs = t is null ? [] : TaskSubtree(t.Id).ToHashSet();
        var all = new List<FileVersion>();
        if (t is not null && PendingIn(t, path) is var (by, folder))
            all.Add(new FileVersion(Pending, folder.PendingActs().GetValueOrDefault(path, "M"), Now, by.Id, by.Rejected ? "Rejected edits" : "Edits not recorded yet", FeatureOf(by)));
        foreach (var g in RecordingsOfFile(s, path))
        {
            var first = g.Changes[0];
            var task = TaskOfGroup(g.Group);
            all.Add(new FileVersion(g.Group, s.ActsOf(s.Group(g.Group)).GetValueOrDefault(path, "M"),
                RecordingOf(g.Group)?.Time ?? Millis(g.Changes[^1].Time), task?.Id,
                first.Origin == Imported ? "The original file" : task?.Title ?? first.Intent, first.Origin));
        }
        if (all.Count == 0) return null;
        var shown = all.Where(v => v.Id == Pending || InPeriod(v.Time)).ToList();
        if (shown.Count == 0) return null;
        // Picked: the one asked for, else what the picked task did last (not recorded yet, or its latest recording).
        var si = shown.FindIndex(v => v.Id == U.Version);
        if (si < 0) si = shown.FindIndex(v => v.Task is not null && subs.Contains(v.Task));
        if (si < 0) si = 0;
        var oi = shown.FindIndex(v => v.Id == U.Compare);
        if (oi == si) oi = -1;
        return new HistoryView(shown, all.Count - shown.Count, si, oi, subs);
    }

    /// <summary>The id of History's entry for the edits not recorded yet.</summary>
    public const string Pending = "pending";

    /// <summary>The recordings that changed a file, newest first, each with its changes to the file in order.</summary>
    private static List<(string Group, List<Change> Changes)> RecordingsOfFile(Solution s, string path)
        => s.ChangesOfFile(path).GroupBy(c => c.Group)
            .Select(g => (g.Key, g.OrderBy(c => c.Time).ToList()))
            .OrderByDescending(g => g.Item2[^1].Time).ToList();

    /// <summary>The changes a version is made of in the file: a recording's, or none for the edits not recorded yet.</summary>
    private List<Change> ChangesOf(Solution s, FileVersion v, string path)
        => v.Id == Pending ? [] : s.ChangesOfFile(path).Where(c => c.Group == v.Id).ToList();

    /// <summary>The picked file after a version, and as the recording before it left it.</summary>
    public (string? Before, string? After) TextsOf(FileVersion v) => Safely(() => ReadTextsOf(v), (null, null));

    private (string? Before, string? After) ReadTextsOf(FileVersion v)
    {
        if (U.File is not { } path || Sol(Task(U.Task) is { } t ? ProjectOf(t) : U.Project) is not { } s) return (null, null);
        if (v.Id == Pending) return Task(U.Task) is { } its && PendingIn(its, path) is var (_, folder) ? (folder.BaseText(path), folder.DiskText(path)) : (null, null);
        var cs = ChangesOf(s, v, path);
        if (cs.Count == 0) return (null, null);
        return (s.TextAt(s.SetAt(cs[0], including: false), path), s.TextAt(s.SetAt(cs[^1], including: true), path));
    }

    /// <summary>The changes a version's file is built from: everything its feature had when it was made.</summary>
    private HashSet<string> SetAfter(Solution s, FileVersion v, string path)
        => v.Id == Pending ? s.SetOf(v.Feature ?? s.Head) : ChangesOf(s, v, path) is [.., var last] ? s.SetAt(last, including: true) : [];

    /// <summary>ChangeGraph's origin for the files it found when the repository was made (release r0).</summary>
    private const string Imported = "(import)";

    /// <summary>A version's short name: "this task", "edits not recorded yet", the original file, or the task's title.</summary>
    public string NameOf(FileVersion x)
        => x.Id == Pending ? Task(x.Task) is { Rejected: true } ? "rejected edits" : "edits not recorded yet"
            : x.Feature == Imported ? "the original file"
            : x.Task is not null && x.Task == U.Task ? "this task, " + When(x.Time)
            : x.Title;

    /// <summary>The line under a History entry: its feature and time.</summary>
    public string DetailOf(FileVersion x)
        => string.Join(" · ", new[]
        {
            x.Feature == Imported ? "as the solution was first recorded" : x.Feature is { Length: > 0 } f ? "/" + f : null,
            x.Id == Pending ? Task(x.Task) is { Rejected: true } ? "not recorded" : "not recorded yet" : When(x.Time),
        }.Where(s => !string.IsNullOrEmpty(s)));

    // ---------- Markdown for the viewers in Changes ----------

    /// <summary>
    /// What a version of the file is for: the description written when the latest recording up to it that changed the
    /// file was made (in the version's own feature and those it builds on). Null when none was written yet.
    /// </summary>
    public string? AboutOf(FileVersion v)
        => Safely(() => U.File is { } path && Sol(U.Project) is { } s ? AboutIn(s, SetAfter(s, v, path), path, SaidHere()) : null, null);

    /// <summary>
    /// The latest description of a file among a set of changes: as ChangeGraph has it, whoever wrote it, or as it came with
    /// a recording here that ChangeGraph hasn't been told of yet.
    /// </summary>
    private static string? AboutIn(Solution s, HashSet<string> set, string path, Dictionary<string, (long Time, Dictionary<string, string> About)> here)
    {
        var said = s.PurposeOf(path, set);
        foreach (var (group, changes) in RecordingsOfFile(s, path))
            if (changes.Any(c => set.Contains(c.Id)) && here.TryGetValue(group, out var rec) && rec.About.GetValueOrDefault(path) is { Length: > 0 } about)
                return said is { } x && Millis(x.Time) >= rec.Time ? x.Text : about;
        return said?.Text;
    }

    /// <summary>What was said about files with the recordings here, by recording: a copy, so another thread can read it.</summary>
    private Dictionary<string, (long Time, Dictionary<string, string> About)> SaidHere()
    {
        var said = new Dictionary<string, (long, Dictionary<string, string>)>(StringComparer.Ordinal);
        foreach (var r in D.Tasks.SelectMany(t => t.Recordings).Where(r => r.About.Count > 0))
            said.TryAdd(r.Group, (r.Time, new(r.About, StringComparer.Ordinal)));
        return said;
    }

    /// <summary>Whether the agent is describing the files a version's recording changed.</summary>
    public bool IsDescribing(FileVersion v) => _running.ContainsKey(AboutKey(v.Id));

    /// <summary>Why a version changed the file: the task and the agent's final reply, and what changed in the file.</summary>
    public string WhyOf(FileVersion v)
    {
        var t = Task(v.Task);
        if (v.Id == Pending)
            return (t is { Rejected: true } ? $"## Rejected\nThese edits aren't recorded in **/{v.Feature}**: *{t.Title}* was rejected. They come back when it is marked as not done."
                : $"## Not recorded yet\nThese edits are recorded into **/{v.Feature}** when *{t?.Title}* is marked as done.")
                   + (t?.Reply is { } reply ? "\n\n" + reply : "");
        if (Sol(U.Project) is not { } s || U.File is not { } path || ChangesOf(s, v, path) is not [var first, ..] cs) return "";
        if (first.Origin == Imported)
            return $"## The original file\nAs it was when the solution's ChangeGraph repository was made (release {s.StartName}), {When(Millis(first.Time))}.";
        var units = string.Join("\n", cs.Select(c => "- " + Cap(c.Summary)).Distinct());
        var footer = $"\n\n**In this file**\n{units}\n\n*Recorded in **/{first.Origin}** by {first.Author}, {When(v.Time)}.*";
        return t is not null
            ? $"## {t.Title}\n\n" + (RecordingOf(v.Id)?.Reply ?? $"*{AgentOf(t).Name} gave no reply.*") + footer
            : $"## {first.Intent}" + footer;
    }
}
