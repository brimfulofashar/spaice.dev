using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using VersionControl.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Changes;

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

/// <summary>The files tasks changed, their history and their descriptions, for the Changes blade and the commands.</summary>
[Part]
public sealed class TaskChanges(AppData data, Activity activity, Solutions solutions, Tree tree, TaskBook book, Workers workers, Period period, TaskFolders folders) : IFollowsUser, IFollowsTasks
{
    /// <summary>With a task, the first file it changed in the period is picked.</summary>
    public void Arrived()
    {
        if (data.U.File is null && book.Task(data.U.Task) is { } task) data.U.File = FilesOf(task).FirstOrDefault(r => r.Pending || period.InPeriod(r.Time))?.Path;
    }

    /// <summary>The first file it changed is shown, if nothing was picked.</summary>
    public AfterRun? RunEnds(WorkTask t, bool ok, string? reply)
    {
        if (data.U.Task == t.Id) data.U.File ??= FilesOf(t).FirstOrDefault()?.Path;
        return null;
    }

    /// <summary>What it had changed is looked at anew.</summary>
    public void Rejected(WorkTask t)
    {
        if (data.U.Task != t.Id) return;
        data.U.File = data.U.Version = data.U.Compare = null;
        Arrived();
    }

    // ---------- diff ----------

    /// <summary>How many lines a change adds and removes, by the same line diff (DiffPlex) the Changes blade draws.</summary>
    public static (int Added, int Removed) LineStat(string? before, string? after)
    {
        if (IsBinary(before) || IsBinary(after)) return (0, 0);
        if (string.IsNullOrEmpty(before)) return (LineCount(after), 0);
        if (string.IsNullOrEmpty(after)) return (0, LineCount(before));
        var result = DiffPlex.Differ.Instance.CreateLineDiffs(before, after, ignoreWhitespace: false);
        return (result.DiffBlocks.Sum(d => d.InsertCountB), result.DiffBlocks.Sum(d => d.DeleteCountA));
    }

    /// <summary>Whether a file's text, as ChangeGraph keeps it, stands for a binary file (an image, a font).</summary>
    public static bool IsBinary(string? text) => Solution.IsBinary(text);

    /// <summary>
    /// What a change did to a binary file, in place of a line diff: "binary, 12 KB" when it was added, "binary, 12 KB →
    /// 14 KB" when it was replaced, "binary, was 12 KB" when it was deleted. Null for a text file.
    /// </summary>
    /// <param name="path">The file, whose size is read from the folder when it isn't recorded yet.</param>
    public string? BinaryNote(string? before, string? after, string path)
    {
        if (!IsBinary(before) && !IsBinary(after)) return null;
        var s = solutions.Sol(data.U.Project);
        var folder = book.Task(data.U.Task) is { } its ? folders.PendingIn(its, path)?.Folder ?? s : s;
        string Size(string t) => !IsBinary(t) ? SizeText(System.Text.Encoding.UTF8.GetByteCount(t)) : Safely(() => s?.BinarySize(t, path, folder!), null) is { } n ? SizeText(n) : "size unknown";
        if (string.IsNullOrEmpty(before)) return $"binary, {Size(after!)}";
        if (string.IsNullOrEmpty(after)) return $"binary, was {Size(before)}";
        return before == after ? $"binary, {Size(after)}, the same" : $"binary, {Size(before)} → {Size(after)}";
    }

    /// <summary>The changed lines with two lines around each, "+" added and "-" removed; at most <see cref="Words.OutputMax"/> lines.</summary>
    public static string UnifiedDiff(string? before, string? after)
    {
        var model = DiffPlex.DiffBuilder.InlineDiffBuilder.Diff(before ?? "", after ?? "", ignoreWhiteSpace: false);
        var lines = model.Lines;
        var keep = new bool[lines.Count];
        for (var i = 0; i < lines.Count; i++)
            if (lines[i].Type is DiffPlex.DiffBuilder.Model.ChangeType.Inserted or DiffPlex.DiffBuilder.Model.ChangeType.Deleted)
                for (var j = Math.Max(0, i - 2); j <= Math.Min(lines.Count - 1, i + 2); j++) keep[j] = true;
        var sb = new StringBuilder();
        var shown = 0;
        var gap = false;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!keep[i]) { gap = true; continue; }
            if (gap && sb.Length > 0) sb.AppendLine("…");
            gap = false;
            if (++shown > OutputMax) { sb.AppendLine("… (more not shown)"); break; }
            var mark = lines[i].Type switch
            {
                DiffPlex.DiffBuilder.Model.ChangeType.Inserted => "+ ",
                DiffPlex.DiffBuilder.Model.ChangeType.Deleted => "- ",
                _ => "  ",
            };
            sb.AppendLine(mark + lines[i].Text);
        }
        return sb.ToString().TrimEnd('\r', '\n');
    }

    /// <summary>The files a task and its sub-tasks changed: recorded, and not recorded yet.</summary>
    public List<FileRow> FilesOf(WorkTask t) => Safely(() => ReadFilesOf(t), []);

    private List<FileRow> ReadFilesOf(WorkTask t)
    {
        var rows = new Dictionary<string, FileRow>(StringComparer.Ordinal);
        if (solutions.Sol(t.Project) is not { } s) return [];
        foreach (var x in book.TaskSubtree(t.Id).Select(book.Task).OfType<WorkTask>())
            foreach (var r in x.Recordings)
                foreach (var (path, act) in s.ActsOf(s.Group(r.Group)))
                    rows[path] = new FileRow(path, rows.TryGetValue(path, out var was) && was.Act == "A" && act != "D" ? "A" : act, x.Id, r.Time, false);
        foreach (var (x, folder) in folders.EditsOf(t))
            foreach (var (path, act) in folder.PendingActs())
                if (!(rows.TryGetValue(path, out var was) && was.Pending))
                    rows[path] = new FileRow(path, was is { Act: "A" } && act != "D" ? "A" : act, x.Id, Now, true);
        return rows.Values.OrderBy(r => r.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>The files of the task's feature, with the files its edits not recorded yet created.</summary>
    public HashSet<string> SolutionFiles(WorkTask t) => Safely(() => ReadSolutionFiles(t), []);

    private HashSet<string> ReadSolutionFiles(WorkTask t)
    {
        if (solutions.Sol(t.Project) is not { } s) return [];
        var files = s.FilesOf(t.Feature).ToHashSet(StringComparer.Ordinal);
        foreach (var (_, folder) in folders.EditsOf(t))
            foreach (var (path, act) in folder.PendingActs()) if (act == "A") files.Add(path);
        return files;
    }

    public ChangesView? Changes()
    {
        if (book.Task(data.U.Task) is not { } t) return null;
        var all = FilesOf(t);
        var shown = all.Where(r => r.Pending || period.InPeriod(r.Time)).ToList();
        return new ChangesView(shown, all.Count - shown.Count, book.TaskSubtree(t.Id).ToHashSet());
    }

    /// <summary>A file before and after everything a task did to it (its recordings, then its edits not recorded yet).</summary>
    public (string? Before, string? After) TaskTexts(WorkTask t, string path) => Safely(() => ReadTaskTexts(t, path), (null, null));

    private (string? Before, string? After) ReadTaskTexts(WorkTask t, string path)
    {
        if (solutions.Sol(t.Project) is not { } s) return (null, null);
        var recorded = book.RecordedChanges(t).Where(c => s.PathsOf(c).Contains(path)).OrderBy(c => c.Time).ToList();
        var pending = folders.PendingIn(t, path)?.Folder;
        string? before = recorded.Count > 0 ? s.TextAt(s.SetAt(recorded[0], including: false), path)
            : pending?.BaseText(path);
        string? after = pending is not null ? pending.DiskText(path)
            : recorded.Count > 0 ? s.TextAt(s.SetAt(recorded[^1], including: true), path) : null;
        return (before, after);
    }

    /// <summary>For a binary file, what the task did to it, in place of line counts; null for a text file.</summary>
    public string? BinaryNoteOf(FileRow row)
        => book.Task(data.U.Task) is { } t && TaskTexts(t, row.Path) is var (before, after) ? BinaryNote(before, after, row.Path) : null;

    /// <summary>Lines a task added and removed in a file.</summary>
    public (int Added, int Removed) StatOf(FileRow row)
        => book.Task(data.U.Task) is { } t ? LineStat(TaskTexts(t, row.Path).Before, TaskTexts(t, row.Path).After) : (0, 0);

    /// <summary>
    /// History of the picked file: its edits not recorded yet, then every recording that changed it, by any task in any
    /// feature, newest first. Each is compared with the file as the recording before it left it.
    /// </summary>
    public HistoryView? History() => Safely(ReadHistory, null);

    private HistoryView? ReadHistory()
    {
        // With no task picked, a file of the picked feature: its history is the same, whoever looks.
        var t = book.Task(data.U.Task);
        if (data.U.File is not { } path || t is null && tree.Node(data.U.Node) is null || solutions.Sol(t is null ? data.U.Project : t.Project) is not { } s) return null;
        var subs = t is null ? [] : book.TaskSubtree(t.Id).ToHashSet();
        var all = new List<FileVersion>();
        if (t is not null && folders.PendingIn(t, path) is var (by, folder))
            all.Add(new FileVersion(Pending, folder.PendingActs().GetValueOrDefault(path, "M"), Now, by.Id, by.Rejected ? "Rejected edits" : "Edits not recorded yet", by.Feature));
        foreach (var g in RecordingsOfFile(s, path))
        {
            var first = g.Changes[0];
            var task = book.TaskOfGroup(g.Group);
            all.Add(new FileVersion(g.Group, s.ActsOf(s.Group(g.Group)).GetValueOrDefault(path, "M"),
                // ChangeGraph gives the original files no time of their own, so that everyone has the same ones.
                first.Origin == Imported ? Millis(s.StartTime) : book.RecordingOf(g.Group)?.Time ?? Millis(g.Changes[^1].Time), task?.Id,
                first.Origin == Imported ? "The original file" : task?.Title ?? first.Intent, first.Origin));
        }
        if (all.Count == 0) return null;
        var shown = all.Where(v => v.Id == Pending || period.InPeriod(v.Time)).ToList();
        if (shown.Count == 0) return null;
        // Picked: the one asked for, else what the picked task did last (not recorded yet, or its latest recording).
        var si = shown.FindIndex(v => v.Id == data.U.Version);
        if (si < 0) si = shown.FindIndex(v => v.Task is not null && subs.Contains(v.Task));
        if (si < 0) si = 0;
        var oi = shown.FindIndex(v => v.Id == data.U.Compare);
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
        if (data.U.File is not { } path || solutions.Sol(book.Task(data.U.Task) is { } t ? t.Project : data.U.Project) is not { } s) return (null, null);
        if (v.Id == Pending) return book.Task(data.U.Task) is { } its && folders.PendingIn(its, path) is var (_, folder) ? (folder.BaseText(path), folder.DiskText(path)) : (null, null);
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
        => x.Id == Pending ? book.Task(x.Task) is { Rejected: true } ? "rejected edits" : "edits not recorded yet"
            : x.Feature == Imported ? "the original file"
            : x.Task is not null && x.Task == data.U.Task ? "this task, " + When(x.Time)
            : x.Title;

    /// <summary>The line under a History entry: its feature and time.</summary>
    public string DetailOf(FileVersion x)
        => string.Join(" · ", new[]
        {
            x.Feature == Imported ? "as the solution was first recorded" : x.Feature is { Length: > 0 } f ? "/" + f : null,
            x.Id == Pending ? book.Task(x.Task) is { Rejected: true } ? "not recorded" : "not recorded yet" : When(x.Time),
        }.Where(s => !string.IsNullOrEmpty(s)));

    // ---------- Markdown for the viewers in Changes ----------

    /// <summary>
    /// What a version of the file is for: the description written when the latest recording up to it that changed the
    /// file was made (in the version's own feature and those it builds on). Null when none was written yet.
    /// </summary>
    public string? AboutOf(FileVersion v)
        => Safely(() => data.U.File is { } path && solutions.Sol(data.U.Project) is { } s ? AboutIn(s, SetAfter(s, v, path), path, SaidHere()) : null, null);

    /// <summary>
    /// The latest description of a file among a set of changes: as ChangeGraph has it, whoever wrote it, or as it came with
    /// a recording here that ChangeGraph hasn't been told of yet.
    /// </summary>
    public static string? AboutIn(Solution s, HashSet<string> set, string path, Dictionary<string, (long Time, Dictionary<string, string> About)> here)
    {
        var said = s.PurposeOf(path, set);
        foreach (var (group, changes) in RecordingsOfFile(s, path))
            if (changes.Any(c => set.Contains(c.Id)) && here.TryGetValue(group, out var rec) && rec.About.GetValueOrDefault(path) is { Length: > 0 } about)
                return said is { } x && Millis(x.Time) >= rec.Time ? x.Text : about;
        return said?.Text;
    }

    /// <summary>What was said about files with the recordings here, by recording: a copy, so another thread can read it.</summary>
    public Dictionary<string, (long Time, Dictionary<string, string> About)> SaidHere()
    {
        var said = new Dictionary<string, (long, Dictionary<string, string>)>(StringComparer.Ordinal);
        foreach (var r in data.D.Tasks.SelectMany(t => t.Recordings).Where(r => r.About.Count > 0))
            said.TryAdd(r.Group, (r.Time, new(r.About, StringComparer.Ordinal)));
        return said;
    }

    /// <summary>Whether the agent is describing the files a version's recording changed.</summary>
    public bool IsDescribing(FileVersion v) => activity.IsRunning(Activity.AboutKey(v.Id));

    /// <summary>Why a version changed the file: the task and the agent's final reply, and what changed in the file.</summary>
    public string WhyOf(FileVersion v)
    {
        var t = book.Task(v.Task);
        if (v.Id == Pending)
            return (t is { Rejected: true } ? $"## Rejected\nThese edits aren't recorded in **/{v.Feature}**: *{t.Title}* was rejected. They come back when it is marked as not done."
                : $"## Not recorded yet\nThese edits are recorded into **/{v.Feature}** when *{t?.Title}* is marked as done.")
                   + (t?.Reply is { } reply ? "\n\n" + reply : "");
        if (solutions.Sol(data.U.Project) is not { } s || data.U.File is not { } path || ChangesOf(s, v, path) is not [var first, ..] cs) return "";
        if (first.Origin == Imported)
            return $"## The original file\nAs it was when the solution's ChangeGraph repository was made (release {s.StartName}), {When(v.Time)}.";
        var units = string.Join("\n", cs.Select(c => "- " + Cap(c.Summary)).Distinct());
        var footer = $"\n\n**In this file**\n{units}\n\n*Recorded in **/{first.Origin}** by {first.Author}, {When(v.Time)}.*";
        return t is not null
            ? $"## {t.Title}\n\n" + (book.RecordingOf(v.Id)?.Reply ?? $"*{workers.AgentOf(t).Name} gave no reply.*") + footer
            : $"## {first.Intent}" + footer;
    }
}
