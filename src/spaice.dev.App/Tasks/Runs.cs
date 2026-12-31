using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;

namespace spaice.dev.App.Tasks;

/// <summary>An agent's run for a task, from the prompt to what follows from it.</summary>
[Part]
public sealed class Runs(AppData data, Activity activity, Notices notices, TaskBook book, Workers workers, AgentTurns agents, Period period, TaskFolders folders,
    LiveEdits live, ReadingCopies copies, Overlaps overlaps, TaskChanges changes, JobList jobs, Navigation go, SolutionFolder solution, RepositoryNotes notes,
    Briefs briefs, Hooks hooks)
{
    /// <summary>Has the task's agent work on a prompt.</summary>
    /// <param name="silent">Whether the prompt is the app's own, which the chat doesn't show as said by the user.</param>
    public Task<bool> Begin(WorkTask task, Project p, Solution s, string text, bool silent = false) => Run(task, p, s, text, Open(task, text, silent));

    /// <summary>The task's agent is at work from now on, for a prompt; returns what stops it.</summary>
    public CancellationTokenSource Open(WorkTask task, string text, bool silent = false)
    {
        if (!book.InPlace(task)) task.Own = true;
        foreach (var x in hooks.Of<IFollowsTasks>()) x.Begins(task);
        if (!silent) task.Say("you", text);
        var cancel = activity.Runs(task.Id);
        jobs.JobStarts(task);
        notices.Problem = null;
        data.Commit();
        return cancel;
    }

    /// <summary>
    /// Sends a prompt of a task that works in the solution folder, since it was begun before tasks had folders of their
    /// own. The folder is switched to its feature first, and only one such task at a time may have edits not recorded yet.
    /// </summary>
    public Task? StartInPlace(WorkTask task, Project p, Solution s, string text)
    {
        if (workers.InUse(p.Id) is { } use) { notices.Fail(use); return null; }
        if (!solution.FolderIsFree(task, p, s)) return null;
        period.StretchPeriodToNow();
        if (s.IsDirty && p.Editing is null)
            task.Say("note", $"The folder already had edits not recorded yet ({string.Join(", ", s.DirtyFiles().Take(5))}); they'll be recorded with this task.");
        p.Editing = task.Id;
        return Begin(task, p, s, text);
    }

    /// <summary>Has the agent work on a prompt of the task; returns whether it finished without a problem (or being stopped).</summary>
    public async Task<bool> Run(WorkTask task, Project p, Solution s, string text, CancellationTokenSource cancel)
    {
        var agent = workers.AgentOf(task);
        var fresh = task.Session is null;
        // The change it asked for in another feature is made in the folder of that change's own task.
        var also = workers.MakesFor(task);
        var did = false;
        LiveEdits.Watch? watch = null;
        var shows = agents.Shows(task, agent, also is null ? null : e => CliAgent.Within(folders.FolderPath(also), e, $"/{also.Feature}: "), e =>
        {
            did |= e.Kind is "text" or "tool";
            if (e.Kind == "tool") watch?.Stir();
            if (e.Kind == "tool" && activity.IsRunning(task.Id)) overlaps.CompareSoon(p.Id, live: true);
        }, said: text => TaskNames.Take(task, text));

        // The agent doesn't wait for this: a publish under way would hold it up.
        notes.KeepTask(p, s, task, start: true);
        AgentResult result;
        try
        {
            if (await agents.Turn(task, cancel.Token))
            {
                await folders.Prepare(task, p, s, cancel.Token);
                if (also is not null) await folders.Prepare(also, p, s, cancel.Token);
                if (task.Own) watch = live.Follow(also is null ? [task] : [task, also]);
            }
            var copy = cancel.IsCancellationRequested ? null : await copies.CopyWithUses(task, p, s);
            var brief = await Task.Run(briefs.PrepareBrief(task, copy));
            var request = new AgentRequest(folders.WorkFolder(task), Rules.WithRejection(task, text), task.Session, task.Own ? BuildsWith.ForAgent(p) : p.Commands, AgentMode.Edit, System: brief, Read: copy, Also: also is null ? null : folders.FolderPath(also),
                Beside: task.Mends is { Folder: var together } && Directory.Exists(together) ? together : null);
            result = cancel.IsCancellationRequested ? new AgentResult(task.Session, null, "Stopped.") : await agents.Ask(agent, p, request, shows, cancel.Token, task.Feature);
        }
        catch (Exception ex)
        {
            result = new AgentResult(task.Session, null, ex.Message);
        }

        if (watch is not null) await watch.DisposeAsync();
        if (result.Reply is { } reply) result = result with { Reply = TaskNames.Take(task, reply) };
        var stopped = cancel.IsCancellationRequested;
        // What the agent changed is looked up before the window shows it, and not on its thread.
        if (task.Own) await folders.LookAt(task);
        else
            try { await Task.Run(s.LookAgain); }
            catch (Exception) { /* what reads it next says so; the task has to end either way */ }
        if (also is not null) await folders.LookAt(also);
        activity.Ran(task.Id);
        agents.EndTurn(task);
        // A first prompt that failed before it did anything (it isn't signed in, say) doesn't tie the task to the agent.
        if (fresh && !did && result is { Error: not null, Reply: null }) task.ForgetSession();
        else task.KeepSession(agent.Id, result.Session);
        var ok = result.Error is null && !stopped;
        // It was told now, unless it never got to read it.
        if ((did || result.Error is null) && !text.StartsWith('/')) task.RejectedFor = null;
        var others = hooks.Of<IFollowsTasks>();
        if (result.Reply is { Length: > 0 } whole) task.Answered(whole, ok ? others.Aggregate(whole, (said, x) => x.Shown(task, said)) : whole);
        if (result.Error is { } error) task.Say("error", error);
        activity.Went(task.Id, ok);
        var follows = others.Select(x => x.RunEnds(task, ok, result.Reply)).OfType<AfterRun>().ToList();
        if (p.Editing == task.Id && !s.IsDirty) p.Editing = null;
        // Show the first file it changed, if nothing was picked.
        if (data.U.Task == task.Id && data.U.File is null) data.U.File = changes.FilesOf(task).FirstOrDefault()?.Path;
        if (follows.TrueForAll(x => x.Over)) jobs.JobEnds(task, stopped ? null : result.Error is null ? JobEnd.Finished : JobEnd.Problem);
        data.Commit();
        notes.KeepTask(p, s, task);
        var goesOn = follows.Select(x => x.GoOn()).ToList();
        foreach (var x in others) x.Freed(p.Id, but: task);
        return (await Task.WhenAll(goesOn)).All(x => x) && ok;
    }

    /// <summary>
    /// Says why a task can't be worked on now, if it can't: it builds on what the tasks above it did and they on what it
    /// does, so of those only one at a time is at work or has edits not recorded yet.
    /// </summary>
    public bool BusyInChain(WorkTask t)
    {
        if (book.TaskChain(t).Select(x => x.Id).Union(book.TaskSubtree(t.Id)).Where(id => id != t.Id).Select(book.Task).OfType<WorkTask>().FirstOrDefault(x => workers.IsBusy(x) || book.HasEdits(x)) is not { } other) return false;
        var which = $"“{other.Title}”, {(book.TaskChain(t).Contains(other) ? "which this is a sub-task of" : "a sub-task of this one")},";
        if (activity.IsRecording(other.Id)) notices.Fail($"{which} is being recorded. Wait a moment for it to finish.");
        else if (activity.IsClosing(other.Id)) notices.Fail($"{which} {Workers.ClosingText(other)}. Wait a moment for it to finish.");
        else if (activity.IsRunning(other.Id)) notices.Fail((activity.IsTesting(other.Id) ? $"{which} is being tested." : $"{workers.AgentOf(other).Name} is working on {which.TrimEnd(',')}.") + " Wait for it to finish, then mark that task as done.", "Open that task", () => go.GoTo(other));
        else notices.Fail($"{which} has edits not recorded yet. Mark it as done to record them, or discard them, first.", "Open that task", () => go.GoTo(other));
        return true;
    }

    /// <summary>
    /// Sends a task's queued prompt: the feature is linked to those it uses, and the agent works in the task's folder.
    /// Returns whether it finished without a problem.
    /// </summary>
    public async Task<bool> RunQueued(WorkTask t, Project p, Solution s)
    {
        if (t.Queued is not { } text) return false;
        if (activity.Shaping(p.Id) is { } shaping) { notices.Fail(shaping); return false; }
        if (book.InPlace(t))
        {
            if (workers.InUse(p.Id) is { } use) { notices.Fail(use); return false; }
            if (!solution.FolderIsFree(t, p, s)) return false;
            p.Editing = t.Id;
        }
        else if (BusyInChain(t)) return false;
        var feature = t.Feature;
        // What it was to build on may have been rejected since the plan was made. A feature with nothing in it isn't used.
        var without = book.DoesWithout(t);
        var empty = without.Select(x => x.Feature).Where(f => Safely(() => s.OwnFiles(f).Count == 0, false)).ToList();
        foreach (var x in without) text += $"\n\n“{x.Title}” in /{x.Feature} was to come before this. The user rejected it{Rules.Saying(x)}. So it isn't there: do without it. {Rules.NotAnotherWay}";
        List<string> linked;
        try
        {
            linked = s.Link(feature, t.Uses.Where(u => s.HasFeature(u) && !empty.Contains(u) && FeatureMap.Usable(feature, u)));
        }
        catch (CgException ex)
        {
            t.Say("error", ex.Message);
            notices.Fail(ex.Message);
            data.Commit();
            return false;
        }
        if (linked.Count > 0) t.Say("note", $"/{feature} uses {string.Join(", ", linked.Select(f => "/" + f))} from now on: their work stays in their own features, and goes along when /{feature} is published or released.");
        t.Queued = null;
        return await Begin(t, p, s, text, silent: t.AskedBy is not null || t.Messages.Exists(m => m.Who == "you"));
    }
}
