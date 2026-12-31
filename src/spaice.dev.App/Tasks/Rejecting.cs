using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Tasks;

/// <summary>A task can end in three ways: done, with its edits recorded; deleted, with all of it gone; or rejected. A rejected task is closed as a done one is, so that nothing waits for it, but nothing of it is recorded. It stays in the list with its chat and what it had changed, and can be taken up again as it was left.</summary>
[Part]
public sealed class Rejecting(AppData data, Activity activity, Tidier tidier, Notices notices, Solutions solutions, TaskBook book, Workers workers, Period period,
    TaskFolders folders, Overlaps overlaps, TaskChanges changes, JobList jobs, Navigation go, RepositoryNotes notes, Runs runs,
    Removing removing, StrayEdits strayEdits, Completing completing, Hooks hooks, Plans plans)
{
    /// <summary>
    /// Rejects a task, with its open sub-tasks: they are closed, and what they changed is kept to look at but not recorded.
    /// What waited for it goes on without it.
    /// </summary>
    /// <param name="why">The user's reason, for the task's history and for the agents that go on without it, or with it later.</param>
    public async Task Reject(string id, string? why = null)
    {
        if (book.Task(id) is not { Done: false } t || activity.IsClosing(id)) return;
        if (solutions.Proj(t.Project) is not { } p) return;
        if (book.IsQuestion(t)) { notices.Fail("A question records nothing, so there is nothing to reject: mark it as done, or delete it."); return; }
        var all = book.TaskSubtree(id).Select(book.Task).OfType<WorkTask>().Where(x => !x.Done).ToList();
        if (workers.AtWork(p.Id, all.Contains) is { } busy) { notices.Fail(busy); return; }
        if (workers.IsBuilding(t)) { notices.Fail(activity.IsBuilding(id) ? "Its plan is building now. Stop the plan first." : "Its plan is building now. Stop the plan first, or wait until this part is built."); return; }
        if (t is { AskedBy: not null, Queued: not null } && book.Task(t.AskedBy) is { } asker && book.WaitsFor(asker) == t)
        {
            notices.Fail($"This change hasn't been begun yet, and “{asker.Title}” waits for it. Say there that it isn't to be made.", "Open that task", () => go.GoTo(asker));
            return;
        }
        if (all.Exists(x => !x.Own && book.HasEdits(x))) { notices.Fail("This task works in the solution folder, where its edits can't be kept once it is closed. Mark it as done to record them, or discard them, first."); return; }
        // The parts of its plan that nobody has begun were only made for it.
        all.AddRange(data.D.Tasks.Where(x => x.PartOf is { } whole && all.Exists(y => y.Id == whole) && x is { Done: false, Queued: not null } && !all.Contains(x)).ToList());

        using var closing = activity.Closes([.. all.Select(x => x.Id)]);
        data.Commit();
        var kept = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            // One taken up and rejected again right away: what was kept of it is still being removed.
            await tidier.Tidying;
            foreach (var x in all)
            {
                if (folders.FolderOf(x) is not { } folder) continue;
                var path = folders.KeptPath(x);
                // Looked at anew: the user may have changed something there by hand.
                kept[x.Id] = await Task.Run(() =>
                {
                    folder.LookAgain();
                    if (folder.IsDirty) KeptEdits.Keep(folder, path);
                    return folder.DirtyFiles().Count;
                });
            }
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            // All stay open, with their folders as they were.
            closing.Dispose();
            notices.Fail("Not rejected: what the task changed couldn't be kept. " + ex.Message);
            return;
        }

        var reason = why?.Trim() is { Length: > 0 } said ? ": " + (said[^1] is '.' or '!' or '?' ? said : said + ".") : ".";
        foreach (var x in all)
        {
            var files = kept.GetValueOrDefault(x.Id);
            folders.ForgetKept(x);
            x.Reject(with: x == t ? null : t, why?.Trim() ?? "", kept: files > 0);
            closing.OverFor(x.Id);
            strayEdits.ForgetStrays(x.Id);
            LetGo(x);
            folders.DropFolder(x);
            x.Say("note", (x == t ? "Rejected" + reason : $"Rejected with “{t.Title}”.")
                           + (files > 0 ? $" What it changed in {Plural(files, "file")} isn't recorded. It is kept here, to look at." : "")
                           + (x.Recordings.Count > 0 ? $" What it recorded before stays in /{x.Feature}." : ""));
            jobs.JobEnds(x, null);
        }
        closing.Dispose();
        if (data.U.Task == id) (data.U.File, data.U.Version, data.U.Compare) = (changes.FilesOf(t).FirstOrDefault(r => r.Pending || period.InPeriod(r.Time))?.Path, null, null);
        data.Commit();
        overlaps.Edited(p.Id);
        if (solutions.Sol(p.Id) is { } s)
            foreach (var x in all.Where(x => notes.NotesOf(x) is not null)) notes.KeepTask(p, s, x);
        foreach (var x in hooks.Of<IFollowsTasks>()) x.Freed(p.Id);
        // A plan that is building others looks what can begin now. One that ended waits for the user: rejecting starts no agent.
        if (t.PartOf is { } plan && activity.IsBuilding(plan)) plans.LookAgain(plan);
    }

    /// <summary>Nothing waits for a rejected task, and it waits for nothing.</summary>
    private void LetGo(WorkTask x)
    {
        // The change it waited for: one that nobody has begun was only for it.
        if (x.Handing is not null)
        {
            var waited = book.WaitsFor(x);
            x.StopWaiting();
            if (waited is { Queued: not null }) removing.RemoveTasks([waited.Id]);
        }
        // The task that waited for this change.
        if (book.Task(x.AskedBy) is { } asker && asker.Handing?.Task == x.Id)
        {
            if (asker.StopWaiting())
            {
                asker.Say("note", $"“{x.Title}” in /{x.Feature}, which this one waited for, was rejected. Say how to go on.");
                jobs.JobEnds(asker, null);
            }
        }
    }

    /// <summary>
    /// Takes a rejected task up again: it is open as before, in a folder with the files it worked on and the edits it had.
    /// So are those that were rejected along with it, and the tasks above it that were closed.
    /// </summary>
    public async Task TakeUp(WorkTask t)
    {
        if (book.Task(t.Parent) is { } above && completing.SubTaskRefused(above, "taking up its sub-task again")) return;
        if (solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s) { notices.Fail(solutions.ProjectProblem(t.Project) ?? "The project can't be opened."); return; }
        List<WorkTask> all = [t, .. data.D.Tasks.Where(x => x.Rejected && x.RejectedWith == t.Id)];
        var edited = all.Where(x => x.Kept is not null).ToList();
        // Only one of a task and those under it may have edits.
        if (edited.Exists(runs.BusyInChain)) return;
        if (edited.Find(x => folders.KeptOf(x) is null) is { } lost) { notices.Fail($"The edits “{lost.Title}” had are not in {folders.KeptPath(lost)} any more. Start a new task instead."); return; }
        var back = new Dictionary<string, int>(StringComparer.Ordinal);
        if (edited.Count > 0)
        {
            using var closing = activity.Closes([.. all.Select(x => x.Id)]);
            data.Commit();
            var made = new List<(WorkTask Task, TaskFolder Folder, List<string> Missing)>();
            try
            {
                await tidier.Tidying;
                foreach (var x in edited)
                {
                    var (path, commit, kept) = (folders.FolderPath(x), x.Kept!, folders.KeptOf(x)!);
                    made.Add(await Task.Run(() =>
                    {
                        var folder = s.MakeFolderAt(path, commit);
                        var missing = folder.Copy(p.Folder, p.Copies);
                        kept.PutIn(folder);
                        return (x, folder, missing);
                    }));
                    back[x.Id] = kept.DirtyFiles().Count;
                }
                foreach (var (x, folder, missing) in made)
                {
                    folders.KeepFolder(x, folder);
                    x.WorksOn(folder.Commit, edited: true);
                    folders.DropKept(x);
                    if (missing.Count > 0) x.Say("note", $"Not copied to this task's folder: {string.Join(", ", missing)}. The project's settings say what to copy.");
                    await folders.RunPrepare(x, p, CancellationToken.None);
                }
            }
            catch (Exception ex) when (IsTrouble(ex))
            {
                notices.Fail("What was changed couldn't be put back, so the task stays rejected. Its edits are still kept. " + ex.Message);
                return;
            }
        }
        foreach (var x in book.TaskChain(t).Where(x => x.Done).Union(all).ToList()) x.Reopen();
        foreach (var x in all)
            x.Say("note", "Taken up again." + (back.TryGetValue(x.Id, out var files) ? $" Its edits in {Plural(files, "file")} are back in its folder." : ""));
        if (data.U.Task == t.Id) data.U.Version = data.U.Compare = null;
        data.Commit();
        overlaps.Edited(p.Id);
        foreach (var x in all.Where(x => x.Cg is not null)) notes.KeepTask(p, s, x);
    }
}
