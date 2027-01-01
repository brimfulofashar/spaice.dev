using System.Diagnostics;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Changes;

/// <summary>The solution folder itself: which feature's files it holds, and the edits in it.</summary>
[Part]
public sealed class SolutionFolder(AppData data, Notices notices, Solutions solutions, TaskBook book, Workers workers, TaskFolders folders, Navigation go,
    Hooks hooks)
{
    /// <summary>Throws away the solution folder's edits that are not recorded: its files go back to the current feature's.</summary>
    public void AskDiscardEdits(string projectId)
    {
        if (solutions.Proj(projectId) is not { } p || solutions.Sol(projectId) is not { } s || workers.IsInUse(projectId) || !s.IsDirty) return;
        var files = s.DirtyFiles();
        notices.Ask("Discard edits", $"The edits not recorded yet in the solution folder, in {Plural(files.Count, "file")} ({string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")}), will be thrown away: the files go back to /{s.Head}. This can't be undone.", () =>
        {
            try { s.Change(r => r.Discard()); }
            catch (CgException ex) { notices.Fail(ex.Message); return; }
            p.Editing = null;
            data.Commit();
        }, "Discard");
    }

    /// <summary>Whether a task may use the solution folder, which then holds its feature; says why when it may not.</summary>
    public bool FolderIsFree(WorkTask task, Project p, Solution s)
    {
        s.Touch();
        // The edits not recorded yet belong to another task: only one task at a time may have them.
        if (p.Editing is not null && !s.IsDirty) p.Editing = null;
        if (p.Editing is { } other && other != task.Id && book.Task(other) is { } owner)
        {
            notices.Fail($"“{owner.Title}” has edits not recorded yet in the solution folder, where this task works too. Mark it as done to record them, or discard them, first.",
                "Open that task", () => { go.SelectNode(owner.Node); go.SelectTask(owner.Id); });
            return false;
        }
        var feature = task.Feature;
        if (s.Head == feature) return true;
        if (s.IsDirty && !s.CanCarryTo(feature))
        {
            notices.Fail($"The solution folder has edits not recorded yet in /{s.Head}. Discard them, or record them by finishing their task, before working in /{feature}.",
                "Discard edits…", () => AskDiscardEdits(p.Id));
            return false;
        }
        try { s.Switch(feature); }
        catch (CgException ex) { notices.Fail(ex.Message); return false; }
        return true;
    }

    /// <summary>Throws away the edits of a task and its sub-tasks that aren't recorded: asks first.</summary>
    public void AskDiscardEdits(WorkTask t)
    {
        var all = folders.PendingOf(t);
        if (all.Count == 0) return;
        if (all.Exists(x => workers.IsBusy(x.Task))) { notices.Fail("The task is at work. Wait for it to finish, or stop it, first."); return; }
        if (all.Find(x => !x.Task.Own).Task is not null) { AskDiscardEdits(t.Project); return; }
        var files = all.SelectMany(x => x.Folder.DirtyFiles()).Distinct(StringComparer.Ordinal).ToList();
        notices.Ask("Discard edits", $"The edits not recorded yet in {Plural(files.Count, "file")} ({string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")}) will be thrown away: this task's files go back to those of /{t.Feature}. This can't be undone.", () =>
        {
            foreach (var (task, folder) in all)
                try
                {
                    ((TaskFolder)folder).Discard();
                    task.Edited = false;
                }
                catch (Exception ex) when (IsTrouble(ex)) { notices.Fail(ex.Message); return; }
            data.Commit();
            foreach (var x in hooks.Of<IFollowsTasks>())
            {
                x.Edited(t.Project);
                x.Freed(t.Project);
            }
        }, "Discard");
    }

    // ---------- the solution folder ----------

    /// <summary>Puts a feature's files in the solution folder.</summary>
    public async Task ShowInFolder(FeatureNode n)
    {
        if (solutions.Sol(n.Project) is not { } s || notices.Busy is not null) return;
        if (workers.InUse(n.Project) is { } use) { notices.Fail(use); return; }
        notices.Busy = $"Putting /{n.Feature} in the solution folder…";
        data.Commit();
        string? why = null;
        try
        {
            why = await Task.Run(() =>
            {
                s.Touch();
                if (s.Head == n.Feature) return null;
                if (s.IsDirty && !s.CanCarryTo(n.Feature)) return $"The solution folder has edits not recorded yet in /{s.Head}. Discard them, or start a task there: it takes them along.";
                s.Switch(n.Feature);
                s.PendingActs();
                return null;
            });
        }
        catch (Exception ex) when (IsTrouble(ex)) { why = ex.Message; }
        notices.Busy = null;
        if (why is not null) notices.Fail(why);
        else data.Commit();
    }

    /// <summary>
    /// After a recording: the solution folder shows the feature it went into, when nothing else is going on in the project
    /// and the folder has no edits of its own.
    /// </summary>
    public bool MayFollow(WorkTask t)
        => !data.D.Tasks.Exists(x => x != t && x.Project == t.Project && !book.IsQuestion(x) && (workers.IsBusy(x) || book.HasEdits(x)));

    /// <summary>Opens a folder in the system's file manager.</summary>
    public void OpenFolder(string folder)
    {
        try { OpenPath(folder); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { notices.Fail($"{folder} couldn't be opened: {e.Message}"); }
    }

    /// <summary>What opens a folder; tests take it over.</summary>
    public Action<string> OpenPath { get; set; } = folder =>
    {
        if (!Directory.Exists(folder)) throw new IOException("it is not there.");
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
    };
}
