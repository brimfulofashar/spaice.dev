using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Trouble;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Tasks;

/// <summary>Marks a task as done: what it changed is recorded in its feature. Marks it as not done, too.</summary>
[Part]
public sealed class Completing(AppData data, Activity activity, Notices notices, Solutions solutions, TaskBook book, Workers workers, TaskFolders folders, JobList jobs,
    Navigation go, SolutionFolder solution, RepositoryNotes notes, Runs runs, StrayEdits strayEdits, Descriptions descriptions,
    Hooks hooks)
{
    /// <summary>
    /// Whether a sub-task can't be opened under this task now; says why. While this task, or one above it, has edits not
    /// recorded yet (or the agent is working on it), an open sub-task would only be in the way: it couldn't take a prompt,
    /// since it would work without those edits, and the task above couldn't be done, since it has an open sub-task.
    /// </summary>
    public bool SubTaskRefused(WorkTask above, string doing)
    {
        if (book.IsQuestion(above)) { notices.Fail("A question has no sub-tasks: ask on in its conversation, or pick a feature for work."); return true; }
        // Taking up a task whose own edits come back would leave a sub-task without them.
        if (book.TaskChain(above).Find(x => x is { Rejected: true, Kept: not null }) is { } rejected)
        {
            notices.Fail($"“{rejected.Title}” was rejected, with edits of its own. Mark that task as not done before {doing}.", "Open that task", () => go.GoTo(rejected));
            return true;
        }
        if (book.TaskChain(above).Find(x => workers.IsBusy(x) || book.HasEdits(x)) is not { } owner) return false;
        if (activity.IsRunning(owner.Id))
        {
            notices.Fail($"{workers.AgentOf(owner).Name} is working on “{owner.Title}”. Wait for it to finish, then mark the task as done before {doing}.");
            return true;
        }
        if (activity.IsRecording(owner.Id)) { notices.Fail($"“{owner.Title}” is being recorded. Wait a moment for it to finish before {doing}."); return true; }
        if (activity.IsClosing(owner.Id)) { notices.Fail($"“{owner.Title}” {Workers.ClosingText(owner)}. Wait a moment for it to finish before {doing}."); return true; }
        if (!owner.Own)
        {
            var s = solutions.Sol(above.Project);
            s?.Touch();
            if (s is not { IsDirty: true }) return false;
        }
        notices.Fail($"“{owner.Title}” has edits not recorded yet. Mark it as done to record them, or discard them, before {doing}.",
            "Mark it as done", () => _ = MarkDone(owner.Id));
        return true;
    }

    /// <summary>Whether a task can't be marked as done, or as not done, now; says why.</summary>
    public bool IsHeld(WorkTask t, bool byPlan = false)
    {
        if (workers.MakerOf(t) is not null) { notices.Fail(workers.AtWork(t.Project, x => x == t)!); return true; }
        if (activity.IsRunning(t.Id)) { notices.Fail(workers.AgentOf(t).Name + " is working on this task. Wait for it to finish, or stop it."); return true; }
        if (activity.IsRecording(t.Id) || activity.IsClosing(t.Id)) return true;   // already on its way
        if (byPlan || !workers.IsBuilding(t)) return false;
        notices.Fail("Its plan is building now: each part is marked as done when the agent finishes it. Wait for the plan to finish (or stop it) before marking its tasks as done or not done.");
        return true;
    }

    /// <summary>
    /// Marks a task as done: records its edits into its feature with the task's title as the intent, and has the agent
    /// describe the files it created or changed. Pushing to GitHub is a separate step (<c>/push</c>). A task
    /// can't be done while one of its sub-tasks is open. Marking it as not done again lets it take more prompts; the next completion adds a
    /// second recording.
    /// </summary>
    /// <param name="strays">Where edits go that are in files of other features: "move" (to those) or "here"; null to ask.</param>
    /// <param name="byPlan">Whether its plan marks it as done: nobody else can while that builds it.</param>
    public async Task MarkDone(string id, string? strays = null, bool byPlan = false)
    {
        if (book.Task(id) is not { Done: false } t || IsHeld(t, byPlan)) return;
        var p = solutions.Proj(t.Project);
        var s = solutions.Sol(t.Project);

        var open = book.TaskSubtree(id).Skip(1).Select(book.Task).OfType<WorkTask>().Where(x => !x.Done).ToList();
        if (open.Count > 0)
        {
            notices.Fail($"{Plural(open.Count, "sub-task is", "sub-tasks are")} not done yet: {string.Join(", ", open.Select(x => "“" + x.Title + "”"))}.");
            return;
        }
        if (book.WaitsFor(t) is { } waited) { notices.Fail(Rules.HandingText(waited)); return; }
        if (t is { AskedBy: not null, Queued: not null }) { notices.Fail(Rules.QueuedText(t)); return; }
        if (p is null || s is null) { notices.Fail(solutions.ProjectProblem(t.Project) ?? "The project can't be opened."); return; }

        var folder = folders.FolderOf(t);
        if (t.Base is not null && folder is null && LostEdits(t)) return;
        if (folder is not null && strays != "here" && !byPlan && !await SettleStrays(t, folder, strays, p, s)) return;
        if (strayEdits.ForgetStrays(id)) notices.Problem = null;
        Recording? made = null;
        if (folder is not null || p.Editing == id)
        {
            (var recorded, made) = await Record(t, folder, p, s);
            if (!recorded) return;
        }

        t.Complete();
        jobs.JobEnds(t, made is null ? null : JobEnd.Recorded);
        if (data.U.Task == id) data.U.Version = data.U.Compare = null;
        data.Commit();
        var others = hooks.Of<IFollowsTasks>();
        var meanwhile = others.Select(x => x.Completed(t, made)).ToList();
        foreach (var x in others) x.Freed(p.Id);
        if (made is not null)
        {
            if (p.Remote is null)
            {
                t.Say("note", "No GitHub repository is set for this project, so the recording stays in this folder.");
                data.Commit();
            }
            await descriptions.DescribeRecording(t, p, s, made);
            notes.KeepTask(p, s, t);
        }
        // Its folder was needed until now: the agent finds their conversation only there. Reopened meanwhile, it keeps it.
        if (t is { Done: true, Base: not null } && !workers.IsBusy(t))
        {
            folders.DropFolder(t);
            data.Commit();
        }
        await Task.WhenAll(meanwhile);
        foreach (var x in others) await x.Settled(t);
    }

    /// <summary>The task's folder is not there any more. Says so, and returns true, when edits went with it.</summary>
    private bool LostEdits(WorkTask t)
    {
        var lost = t.Edited;
        folders.DropFolder(t);
        data.Commit();
        if (lost) notices.Fail("This task's folder is not there any more, and the edits in it that weren't recorded are gone with it. Prompt the task again to redo them, or mark it as done as it is.");
        return lost;
    }

    /// <summary>Asks where edits go that are in files of other features, or moves them there. False when the task can't be recorded yet.</summary>
    private async Task<bool> SettleStrays(WorkTask t, TaskFolder folder, string? strays, Project p, Solution s)
    {
        if (strayEdits.FindStrays(t, folder, s) is not { Count: > 0 } elsewhere) return true;
        if (strays is null) { AskStrays(t, elsewhere); return false; }
        if (await strayEdits.MoveStrays(t, folder, elsewhere, p, s) is not { } moved) return false;
        // They are described while this one is recorded.
        foreach (var r in moved) activity.GoesOn(MarkDone(r.Id, "here"));
        return true;
    }

    /// <summary>
    /// Records a task's edits in its feature, not on the window's thread: checking and recording a large project takes some
    /// seconds. Until it is done, the task's files are left alone, and so is the task. Returns whether the task can be
    /// closed now, with what was recorded, if anything was.
    /// </summary>
    private async Task<(bool Done, Recording? Made)> Record(WorkTask t, TaskFolder? folder, Project p, Solution s)
    {
        Recording? made = null;
        List<string> clashing;
        var (about, reply) = (notes.NotesOf(t, start: true)!, t.Reply);
        using (var recording = activity.Records(t.Id))
        {
            jobs.JobStarts(t);
            try
            {
                data.Commit();
                var follow = solution.MayFollow(t);
                var recorded = await Task.Run(() => folder is null ? s.Record(about, reply) : s.RecordFrom(folder, about, reply, follow));
                if (recorded?.Id is { } cg && t.Cg != cg) (t.Cg, t.CgTitle) = (cg, about.Title);
                clashing = recorded?.Clashing ?? [];
                if (folder is not null) t.WorksOn(folder.Commit, clashing.Count > 0);
                if (recorded is { Files: var files, Result: { Changes.Count: > 0 } result })
                {
                    t.Recordings.Add(made = new Recording { Group = result.Changes[0].Group, Time = Now, Reply = reply });
                    t.Say("note", RepositoryNotes.RecordedNote + $"{Plural(result.Changes.Count, "change")} to {Plural(files, "file")} in /{t.Feature}."
                                   + (result.Linked.Count > 0 ? $" It uses other features' work: {string.Join("; ", result.Linked)}." : "")
                                   + (result.Clashes.Count > 0 ? $" Check these, they no longer fit together: {string.Join("; ", result.Clashes)}." : "")
                                   + (result.Drift.Count > 0 ? " " + string.Join(" ", result.Drift) : "")
                                   + (folder is not null && s.Head != t.Feature ? $" The solution folder has the files of /{s.Head}: /folder show puts these there." : "")
                                   + (p.Remote is not null ? " Push the task to send it to GitHub." : ""));
                }
            }
            catch (Exception ex) when (IsTrouble(ex))
            {
                recording.OverFor(t.Id);
                t.Say("error", "Not recorded: " + ex.Message);
                jobs.JobEnds(t, JobEnd.Problem);
                IsStuck(t);
                SayWhyNot(t, folder, p, s, ex.Message);
                return (false, null);
            }
        }
        if (folder is null) p.Editing = null;
        if (clashing.Count == 0) return (true, made);
        IsStuck(t);
        await PutTogether(t, p, s, clashing);
        return (false, null);
    }

    /// <summary>It isn't recorded by itself any more, and what waits for it is told.</summary>
    private void IsStuck(WorkTask t)
    {
        t.Auto = false;
        foreach (var x in hooks.Of<IFollowsTasks>()) x.Stuck(t);
    }

    /// <summary>Says why a task couldn't be recorded, with what to do about it.</summary>
    private void SayWhyNot(WorkTask t, TaskFolder? folder, Project p, Solution s, string why)
    {
        var agent = workers.AgentOf(t).Name;
        if (Safely(() => folder?.Marked() ?? [], []) is { Count: > 0 } marked)
            notices.Fail($"{why} Prompt {agent} to put them together, or do it in the task's folder, then mark the task as done again.",
                $"Ask {agent}", () => { if (!workers.IsBusy(t) && !t.Done) _ = AskToCombine(t, p, s, marked); });
        else if (folder is not null && s.Head == t.Feature && Safely(() => s.IsDirty, false)) notices.Fail(why, "Discard them…", () => solution.AskDiscardEdits(p.Id));
        else notices.Fail(why);
    }

    /// <summary>
    /// After a recording that didn't happen because other work changed the same places: the task's folder has both versions
    /// now, and its agent puts them together. The task stays open, for the user to look at the result before it is recorded.
    /// </summary>
    private Task PutTogether(WorkTask t, Project p, Solution s, List<string> files)
    {
        var agent = workers.AgentOf(t).Name;
        var where = $"{string.Join(", ", files.Take(5))}{(files.Count > 5 ? $" and {files.Count - 5} more" : "")}";
        t.Say("note", $"Not recorded yet: other work recorded in /{t.Feature} meanwhile changed the same places ({where}). {agent} is putting the two together in this task's folder. Look at the result, then mark the task as done again.");
        return AskToCombine(t, p, s, files);
    }

    private Task AskToCombine(WorkTask t, Project p, Solution s, List<string> files)
    {
        var folder = folders.FolderOf(t);
        var marked = Safely(() => folder?.Marked() ?? [], []);
        var rest = files.Except(marked).ToList();
        var text = "While you worked on this task, other work was recorded in the same feature, and the two changed the same places. Your folder now has the feature's newest files with your changes in them."
            + (marked.Count > 0 ? $"\n\nIn these files both versions are marked, the feature's between “<<<<<<< in the feature now” and “=======”, yours from there to “>>>>>>> this work”:\n{string.Join('\n', marked.Select(f => "- " + f))}" : "")
            + (rest.Count > 0 ? $"\n\nIn these files the clash can't be marked: one side removed what the other changed, or the file isn't text and is as you left it. Look at what this task needs of them:\n{string.Join('\n', rest.Select(f => "- " + f))}" : "")
            + "\n\nPut the two together so that both still do what they were made for, and leave no marks. Change nothing else. Then say in a sentence or two how you did it, and what the user should check.";
        return runs.Begin(t, p, s, text, silent: true);
    }

    /// <summary>Asks where edits go that a task made in other features' files.</summary>
    private void AskStrays(WorkTask t, List<(string Path, string Feature)> strays)
    {
        strayEdits.KeepStrays(t, strays);
        notices.Fail(StrayEdits.StrayText(t, strays) + " /done here records them with this task.", strays.Select(x => x.Feature).Distinct().ToList() is [var one] ? $"Move to /{one}" : "Move them there", () => _ = MarkDone(t.Id, "move"));
    }
}
