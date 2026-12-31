using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using VersionControl.Storage;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Tasks;

/// <summary>Adds a sub-task, and deletes a task with those under it.</summary>
[Part]
public sealed class SubTasks(AppData data, Activity activity, Notices notices, Solutions solutions, TaskBook book, Workers workers, Period period, TaskFolders folders,
    Navigation go, Removing removing, Completing completing, CommandLog log, RepositoryNotes notes) : INames
{
    // ---------- names typed in the tree ----------

    char INames.Kind => 't';

    bool INames.Begins(InlineEdit edit)
    {
        if (!edit.IsNew || edit.Parent is not { } parent) return true;
        if (book.Task(parent) is { } above && completing.SubTaskRefused(above, "adding a sub-task")) return false;
        data.U.TaskFolded.Remove(parent);
        return true;
    }

    void INames.Name(InlineEdit edit, string name)
    {
        log.Add("cmd", (edit.IsNew ? "/task sub " : "/task rename ") + name);
        if (edit.IsNew) { if (AddSubTask(edit.Parent, name) is not null) return; }
        else if (book.Task(edit.Id) is { } t) notes.RenameTask(t, name);
        data.Commit();
    }

    /// <summary>Adds a sub-task under a task, in its feature, and picks it. Null when there's no such task, or it can't have one now.</summary>
    public string? AddSubTask(string? parentId, string title)
    {
        if (book.Task(parentId) is not { } parent || completing.SubTaskRefused(parent, "adding a sub-task")) return null;
        period.StretchPeriodToNow();
        var tid = NewId("t-");
        data.D.Tasks.Add(new WorkTask { Id = tid, Node = parent.Node, Parent = parent.Id, Title = title, Time = Now });
        go.SelectTask(tid);
        return tid;
    }

    /// <summary>Deletes a task and its sub-tasks here. What they recorded stays in the feature; edits not recorded yet are discarded.</summary>
    public void AskDeleteTask()
    {
        if (book.Task(data.U.Task) is not { } t) return;
        if (activity.IsRunning(t.Id)) { notices.Fail(workers.AgentOf(t).Name + " is working on this task. Stop it first."); return; }
        var ids = book.TaskSubtree(t.Id);
        if (workers.AtWork(t.Project, x => ids.Contains(x.Id)) is { } busy) { notices.Fail(busy); return; }
        var ns = ids.Count - 1;
        var subs = ns > 0 ? $" and its {Plural(ns, "sub-task")}" : "";
        var p = solutions.Proj(t.Project);
        var pending = folders.PendingOf(t);
        var recorded = ids.Select(book.Task).OfType<WorkTask>().Sum(x => x.Recordings.Count);
        var kept = ids.Select(book.Task).Any(x => x?.Kept is not null);
        var text = $"{t.Title}{subs} will be deleted."
                   + (recorded > 0 ? $" What it recorded ({Plural(recorded, "recording")}) stays in /{t.Feature}." : "")
                   + (ids.Select(book.Task).Any(x => x?.Cg is not null) ? " ChangeGraph keeps its name, the replies and the chat with the repository." : "")
                   + (pending.Count > 0 ? $" Its edits not recorded yet ({Plural(pending.SelectMany(x => x.Folder.DirtyFiles()).Distinct().Count(), "file")}) are thrown away." : "")
                   + (kept ? " The rejected edits kept with it go too." : "")
                   + " This can't be undone."
                   + (t.Done || book.IsQuestion(t) ? "" : " To keep it in the list with its chat and its edits, reject it instead.");
        notices.Ask("Delete task", text, () =>
        {
            if (workers.AtWork(t.Project, x => ids.Contains(x.Id)) is { } now) { notices.Fail(now); return; }
            // Those in folders of their own go with the folders.
            if (pending.Exists(x => !x.Task.Own))
            {
                try { solutions.Sol(t.Project)!.Change(r => r.Discard()); }
                catch (CgException ex) { notices.Fail(ex.Message); return; }
            }
            if (p is not null && p.Editing is { } editing && ids.Contains(editing)) p.Editing = null;
            // Its recordings stay in the repository, and don't come back as tasks from there; nor does it, if it was rejected.
            p?.Adopted.AddRange(ids.Select(book.Task).OfType<WorkTask>().SelectMany(x => x.Recordings.Select(r => r.Group).Append(x.Cg)).OfType<string>().Except(p.Adopted).ToList());
            removing.RemoveTasks(ids);
            go.SelectTask(t.Parent is not null && book.Task(t.Parent) is not null ? t.Parent : null);
        });
    }
}
