using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

// A task can end in three ways: done, with its edits recorded; deleted, with all of it gone; or rejected. A rejected task
// is closed as a done one is, so that nothing waits for it, but nothing of it is recorded. It stays in the list with its
// chat and what it had changed, and can be taken up again as it was left.
public sealed partial class WorkspaceStore
{
    /// <summary>The tasks being rejected, or taken up again: their files are copied in the background.</summary>
    private readonly HashSet<string> _closing = new(StringComparer.Ordinal);

    private readonly Dictionary<string, KeptEdits> _kept = new(StringComparer.Ordinal);

    public bool IsClosing(string taskId) => _closing.Contains(taskId);

    private static string ClosingText(WorkTask t) => t.Rejected ? "is being taken up again" : "is being rejected";

    /// <summary>Where the edits of a rejected task are kept: beside the app's data, and not in the project.</summary>
    private string KeptPath(WorkTask t) => Path.Combine(DataFolder, "kept", ProjectOf(t).Replace(':', '-'), t.Id);

    /// <summary>What a rejected task had changed, or null when it had changed nothing.</summary>
    private KeptEdits? KeptOf(WorkTask t)
    {
        if (t.Kept is null) return null;
        if (_kept.TryGetValue(t.Id, out var had)) return had;
        return Safely(() => KeptEdits.Open(KeptPath(t)), null) is { } kept ? _kept[t.Id] = kept : null;
    }

    private void DropKept(WorkTask t)
    {
        _kept.Remove(t.Id);
        if (t.Kept is null) return;
        t.Kept = null;
        var path = KeptPath(t);
        Tidying = Then(Tidying, () => KeptEdits.Remove(path));
    }

    /// <summary>
    /// Rejects a task, with its open sub-tasks: they are closed, and what they changed is kept to look at but not recorded.
    /// What waited for it goes on without it.
    /// </summary>
    /// <param name="why">The user's reason, for the task's history and for the agents that go on without it, or with it later.</param>
    public async Task Reject(string id, string? why = null)
    {
        if (Task(id) is not { Done: false } t || _closing.Contains(id)) return;
        if (Proj(ProjectOf(t)) is not { } p) return;
        if (IsQuestion(t)) { Fail("A question records nothing, so there is nothing to reject: mark it as done, or delete it."); return; }
        var all = TaskSubtree(id).Select(Task).OfType<WorkTask>().Where(x => !x.Done).ToList();
        if (AtWork(p.Id, all.Contains) is { } busy) { Fail(busy); return; }
        if (IsBuilding(t)) { Fail(_building.Contains(id) ? "Its plan is building now. Stop the plan first." : "Its plan is building now. Stop the plan first, or wait until this part is built."); return; }
        if (t is { AskedBy: not null, Queued: not null } && Task(t.AskedBy) is { } asker && WaitsFor(asker) == t)
        {
            Fail($"This change hasn't been begun yet, and “{asker.Title}” waits for it. Say there that it isn't to be made.", "Open that task", () => GoTo(asker));
            return;
        }
        if (all.Exists(x => !x.Own && HasEdits(x))) { Fail("This task works in the solution folder, where its edits can't be kept once it is closed. Mark it as done to record them, or discard them, first."); return; }
        // The parts of its plan that nobody has begun were only made for it.
        all.AddRange(D.Tasks.Where(x => x.PartOf is { } whole && all.Exists(y => y.Id == whole) && x is { Done: false, Queued: not null } && !all.Contains(x)).ToList());

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Recording = System.Threading.Tasks.Task.WhenAll(Recording, finished.Task);
        foreach (var x in all) _closing.Add(x.Id);
        Commit();
        var kept = new Dictionary<string, int>(StringComparer.Ordinal);
        try
        {
            // One taken up and rejected again right away: what was kept of it is still being removed.
            await Tidying;
            foreach (var x in all)
            {
                if (FolderOf(x) is not { } folder) continue;
                var path = KeptPath(x);
                // Looked at anew: the user may have changed something there by hand.
                kept[x.Id] = await System.Threading.Tasks.Task.Run(() =>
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
            foreach (var x in all) _closing.Remove(x.Id);
            finished.SetResult();
            Fail("Not rejected: what the task changed couldn't be kept. " + ex.Message);
            return;
        }

        var reason = why?.Trim() is { Length: > 0 } said ? ": " + (said[^1] is '.' or '!' or '?' ? said : said + ".") : ".";
        foreach (var x in all)
        {
            var files = kept.GetValueOrDefault(x.Id);
            _kept.Remove(x.Id);
            x.Kept = files > 0 ? x.Base : null;
            (x.Done, x.Rejected, x.RejectedWith, x.RejectedFor, x.Auto) = (true, true, x == t ? null : t.Id, why?.Trim() ?? "", false);
            _closing.Remove(x.Id);
            _strays.Remove(x.Id);
            LetGo(x);
            DropFolder(x);
            Say(x, "note", (x == t ? "Rejected" + reason : $"Rejected with “{t.Title}”.")
                           + (files > 0 ? $" What it changed in {Plural(files, "file")} isn't recorded. It is kept here, to look at." : "")
                           + (x.Recordings.Count > 0 ? $" What it recorded before stays in /{FeatureOf(x)}." : ""));
            JobEnds(x, null);
        }
        finished.SetResult();
        if (U.Task == id) (U.File, U.Version, U.Compare) = (FilesOf(t).FirstOrDefault(r => r.Pending || InPeriod(r.Time))?.Path, null, null);
        Commit();
        CompareSoon(p.Id);
        if (t.Cg is not null && Sol(p.Id) is { } s) KeepTask(p, s, t);
        NextAsked(p.Id);
        // A plan that is building others looks what can begin now. One that ended waits for the user: rejecting starts no agent.
        if (t.PartOf is { } plan && _building.Contains(plan)) _lookAgain.GetValueOrDefault(plan)?.TrySetResult();
    }

    /// <summary>Nothing waits for a rejected task, and it waits for nothing.</summary>
    private void LetGo(WorkTask x)
    {
        // The change it waited for: one that nobody has begun was only for it.
        if (x.Handing is not null)
        {
            var waited = WaitsFor(x);
            x.Handing = null;
            if (waited is { Queued: not null }) RemoveTasks([waited.Id]);
        }
        // The task that waited for this change.
        if (Task(x.AskedBy) is { } asker && asker.Handing?.Task == x.Id)
        {
            var waits = !asker.Handing.Self;
            asker.Handing = null;
            if (waits)
            {
                Say(asker, "note", $"“{x.Title}” in /{FeatureOf(x)}, which this one waited for, was rejected. Say how to go on.");
                JobEnds(asker, null);
            }
        }
    }

    /// <summary>The rejected parts of a plan that a part of it was to build on; all of them for the task itself, which comes last.</summary>
    private List<WorkTask> DoesWithout(WorkTask t)
        => RejectedParts(t).Where(x => t.Parts is not null || t.Uses.Contains(FeatureOf(x))).ToList();

    /// <summary>The parts of the plan a task belongs to that the user rejected, and that left nothing in their features.</summary>
    private List<WorkTask> RejectedParts(WorkTask t)
        => PartsOf(Task(t.PartOf) ?? t).Where(x => x != t && x is { Rejected: true, Recordings.Count: 0 }).ToList();

    /// <summary>What an agent is told of why the user rejected a task: ", saying: “…”", or nothing when they didn't say.</summary>
    private static string Saying(WorkTask t) => t.RejectedFor is { Length: > 0 } why ? $", saying: “{OneLine(why, 600)}”" : "";

    /// <summary>
    /// A prompt with what the agent can't know: that the user had rejected the task, and why. It goes with the first prompt
    /// after the task was taken up again, since the agent's session holds nothing of it. An agent's own command is left as it is.
    /// </summary>
    private static string WithRejection(WorkTask t, string text)
        => t.RejectedFor is null || text.StartsWith('/') ? text
            : $"{text}\n\n(Since your last reply the user rejected this task{Saying(t)}. They have now taken it up again, with the edits it had. "
              + (t.RejectedFor.Length > 0 ? "Keep to what they said, unless this prompt says otherwise.)" : "They gave no reason.)");

    private static void Open(WorkTask t) => (t.Done, t.Rejected, t.RejectedWith) = (false, false, null);

    /// <summary>
    /// Takes a rejected task up again: it is open as before, in a folder with the files it worked on and the edits it had.
    /// So are those that were rejected along with it, and the tasks above it that were closed.
    /// </summary>
    private async Task TakeUp(WorkTask t)
    {
        if (Task(t.Parent) is { } above && SubTaskRefused(above, "taking up its sub-task again")) return;
        if (Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s) { Fail(ProjectProblem(ProjectOf(t)) ?? "The project can't be opened."); return; }
        List<WorkTask> all = [t, .. D.Tasks.Where(x => x.Rejected && x.RejectedWith == t.Id)];
        var edited = all.Where(x => x.Kept is not null).ToList();
        // Only one of a task and those under it may have edits.
        if (edited.Exists(BusyInChain)) return;
        if (edited.Find(x => KeptOf(x) is null) is { } lost) { Fail($"The edits “{lost.Title}” had are not in {KeptPath(lost)} any more. Start a new task instead."); return; }
        var back = new Dictionary<string, int>(StringComparer.Ordinal);
        if (edited.Count > 0)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Recording = System.Threading.Tasks.Task.WhenAll(Recording, finished.Task);
            foreach (var x in all) _closing.Add(x.Id);
            Commit();
            var made = new List<(WorkTask Task, TaskFolder Folder, List<string> Missing)>();
            try
            {
                await Tidying;
                foreach (var x in edited)
                {
                    var (path, commit, kept) = (FolderPath(x), x.Kept!, KeptOf(x)!);
                    made.Add(await System.Threading.Tasks.Task.Run(() =>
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
                    _folders[x.Id] = folder;
                    (x.Base, x.Edited) = (folder.Commit, true);
                    DropKept(x);
                    if (missing.Count > 0) Say(x, "note", $"Not copied to this task's folder: {string.Join(", ", missing)}. The project's settings say what to copy.");
                    await RunPrepare(x, p, CancellationToken.None);
                }
            }
            catch (Exception ex) when (IsTrouble(ex))
            {
                Fail("What was changed couldn't be put back, so the task stays rejected. Its edits are still kept. " + ex.Message);
                return;
            }
            finally
            {
                foreach (var x in all) _closing.Remove(x.Id);
                finished.SetResult();
            }
        }
        foreach (var x in TaskChain(t).Where(x => x.Done).Union(all).ToList()) Open(x);
        foreach (var x in all)
            Say(x, "note", "Taken up again." + (back.TryGetValue(x.Id, out var files) ? $" Its edits in {Plural(files, "file")} are back in its folder." : ""));
        if (U.Task == t.Id) U.Version = U.Compare = null;
        Commit();
        CompareSoon(p.Id);
    }
}
