using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using VersionControl.Text;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Changes;

/// <summary>A file that two open tasks change, each in its own folder.</summary>
/// <param name="Clash">Whether they change it in the same places, or it can't be put together at all: what differs there has to be settled.</param>
public sealed record Overlap(string One, string Other, string Path, bool Clash);

/// <summary>The files more than one open task changes, and whether the changes are in the same places.</summary>
[Part]
public sealed class Overlaps(AppData data, Activity activity, TaskBook book, Workers workers, TaskFolders folders) : IFollowsTasks, IKnowsTasks
{
    /// <summary>The least time between two comparisons while agents are at work, in milliseconds. In a large project it is ten times what one takes.</summary>
    private const int CompareApart = 2_000;

    private readonly Dictionary<string, List<Overlap>> _overlaps = new(StringComparer.Ordinal);
    private readonly HashSet<string> _comparing = new(StringComparer.Ordinal), _compareAgain = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _compareFrom = new(StringComparer.Ordinal);

    /// <summary>The comparisons under way: done when none is.</summary>
    public Task Comparing { get; private set; } = Task.CompletedTask;

    /// <summary>The files that another open task changes too, those in the same places first.</summary>
    public IReadOnlyList<Overlap> OverlapsOf(WorkTask t)
        => _overlaps.GetValueOrDefault(t.Project) is not { } all ? []
            : all.Where(o => (o.One == t.Id || o.Other == t.Id) && book.Task(o.One) is { } a && book.Task(o.Other) is { } b && MayOverlap(a) && MayOverlap(b))
                .Select(o => o.One == t.Id ? o : o with { One = o.Other, Other = o.One }).OrderBy(o => !o.Clash).ToList();

    /// <summary>Whether a task has a folder with edits in it, as far as is known, or somebody making them.</summary>
    private bool MayOverlap(WorkTask t) => t is { Done: false, Own: true, Base: not null } && (t.Edited || activity.IsRunning(t.Id) || workers.MakerOf(t) is not null);

    public void Edited(string project, bool live = false) => CompareSoon(project, live);

    /// <summary>Compares the folders of a project's open tasks, in the background; while that is going on, once more after it.</summary>
    /// <param name="live">Whether an agent is still at work, and more will follow: then not at once, when it was only just done.</param>
    public void CompareSoon(string projectId, bool live = false)
    {
        if (_comparing.Contains(projectId)) _compareAgain.Add(projectId);
        else Comparing = Comparing.IsCompleted ? Compare(projectId, live) : Task.WhenAll(Comparing, Compare(projectId, live));
    }

    private async Task Compare(string projectId, bool live)
    {
        _comparing.Add(projectId);
        try
        {
            for (; ; live = true)
            {
                if (live && _compareFrom.GetValueOrDefault(projectId) - Environment.TickCount64 is > 0 and var wait) await Task.Delay((int)wait);
                _compareAgain.Remove(projectId);
                var open = data.D.Tasks.Where(t => t.Project == projectId && MayOverlap(t)).Select(t => (t.Id, Folder: folders.FolderOf(t)!, Busy: workers.IsBusy(t))).Where(x => x.Folder is not null).ToList();
                var began = Environment.TickCount64;
                var found = open.Count < 2 ? [] : await Task.Run(() => FindOverlaps(open));
                var now = Environment.TickCount64;
                _compareFrom[projectId] = now + Math.Clamp((now - began) * 10, CompareApart, 60_000);
                // What couldn't be read just now, since an agent is writing there, is looked at again with its next step.
                if (found is not null && !found.SequenceEqual(_overlaps.GetValueOrDefault(projectId) ?? []))
                {
                    _overlaps[projectId] = found;
                    foreach (var pair in found.Where(o => o.Clash).GroupBy(o => (o.One, o.Other))) Warn(pair.Key.One, pair.Key.Other, pair.Select(o => o.Path).ToList());
                    data.Commit();
                }
                if (!_compareAgain.Contains(projectId)) return;
            }
        }
        finally { _comparing.Remove(projectId); }
    }

    /// <summary>The files that two of these folders change; null when one can't be read now. One that somebody works in is read anew, beside what is known of it.</summary>
    private static List<Overlap>? FindOverlaps(List<(string Task, TaskFolder Folder, bool Busy)> open)
    {
        try
        {
            var looks = open.Where(x => Directory.Exists(x.Folder.Folder)).Select(x => (x.Task, Edits: x.Busy ? x.Folder.Peek() : x.Folder.Edits())).ToList();
            var found = new List<Overlap>();
            for (var i = 0; i < looks.Count; i++)
                for (var j = i + 1; j < looks.Count; j++)
                    found.AddRange(looks[i].Edits.Paths.Intersect(looks[j].Edits.Paths, StringComparer.Ordinal).Order(StringComparer.Ordinal)
                        .Select(path => new Overlap(looks[i].Task, looks[j].Task, path, Clashes(looks[i].Edits, looks[j].Edits, path))));
            return found;
        }
        catch (Exception e) when (IsTrouble(e)) { return null; }
    }

    /// <summary>
    /// Whether two edits of a file are in the same lines. Recording goes by the parts of the code, so it can still find
    /// a clash between lines that are apart; that they touch is what can be told at once.
    /// </summary>
    private static bool Clashes(FolderEdits a, FolderEdits b, string path)
    {
        var (one, other) = (a.Now(path), b.Now(path));
        if (one == other) return false;
        // One deletes what the other changes.
        if (one is null || other is null) return true;
        if (Solution.IsBinary(one) || Solution.IsBinary(other)) return true;
        return Meets(a.Before(path) ?? "", one, b.Before(path) ?? "", other) || Meets(b.Before(path) ?? "", other, a.Before(path) ?? "", one);
    }

    /// <summary>
    /// Whether an edit fits a file as another task found it, but not as that task made it. They may have begun from
    /// different versions; what only differs between those isn't the other task's doing.
    /// </summary>
    private static bool Meets(string before, string now, string otherBefore, string otherNow)
        => Diff.Merge3(before, now, otherNow, "", "").Conflict && !Diff.Merge3(before, now, otherBefore, "", "").Conflict;

    /// <summary>Says in both tasks' chats, once, that they change the same places. Further files show in the list of work.</summary>
    private void Warn(string one, string other, List<string> paths)
    {
        if (book.Task(one) is not { } a || book.Task(other) is not { } b) return;
        var where = string.Join(", ", paths.Take(3)) + (paths.Count > 3 ? $" and {Plural(paths.Count - 3, "more file")}" : "");
        foreach (var (t, x) in new[] { (a, b), (b, a) })
        {
            var begins = $"“{x.Title}”{(x.Node == t.Node ? "" : $" in /{x.Feature}")} changes the same places in ";
            if (t.Messages.Exists(m => m.Who == "note" && m.Text.StartsWith(begins, StringComparison.Ordinal))) continue;
            t.Say("note", $"{begins}{where}, and isn't recorded yet either. "
                + (x.Node == t.Node ? "Both can go on: whichever you mark as done second has to be put together with the first." : "Both can go on, but the two have to be settled before a release can hold both.")
                + " To avoid that, stop one of them and discard its edits.");
        }
    }

    /// <summary>What another task changes too, in a line: "“Make it red” changes the same places in css/banner.css".</summary>
    public string OverlapText(Overlap o)
    {
        if (book.Task(o.One) is not { } t || book.Task(o.Other) is not { } other) return "";
        return $"“{OneLine(other.Title, 60)}”{(other.Node == t.Node ? "" : " in /" + other.Feature)} changes {(o.Clash ? "the same places in " + o.Path : o.Path + " too")}";
    }

    public IEnumerable<WorkNote> NotesOf(WorkTask t) => OverlapsOf(t).Select(o => new WorkNote(OverlapText(o), o.Clash ? "same places" : null));

    public IEnumerable<TaskState> StatesOf(WorkTask t)
    {
        if (OverlapsOf(t) is [{ Clash: true } same, ..]) yield return new(100, $"changes the same places as “{book.Task(same.Other)!.Title}”");
    }
}
