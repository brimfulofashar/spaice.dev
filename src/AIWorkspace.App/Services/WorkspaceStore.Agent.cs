using System.Text;
using System.Text.Json;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

// Tasks at work: prompts go to the agent in the task's own folder; completing a task records its edits into the
// task's feature with ChangeGraph and pushes them; once every task of a feature is done, the feature is published.
public sealed partial class WorkspaceStore
{
    private readonly Dictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);

    // ---------- which agent ----------

    /// <summary>The agent a project's new tasks work with.</summary>
    public static AgentInfo AgentOf(Project? p) => Agents.Of(p?.Agent);

    /// <summary>
    /// The agent a task works with: the one whose session it has, since no other can continue it; before its first
    /// prompt has run, its feature's. While the task that asked for its change makes it, that one's.
    /// </summary>
    public AgentInfo AgentOf(WorkTask t)
        => MakerOf(t) is { } maker ? AgentOf(maker) : t.Session is null ? AgentOf(Proj(ProjectOf(t)), FeatureOf(t)) : Agents.Of(t.Agent);

    /// <summary>The picked task's agent, else the picked feature's, else the project's.</summary>
    public AgentInfo CurrentAgent => Task(U.Task) is { } t ? AgentOf(t) : AgentOf(Proj(U.Project), Node(U.Node)?.Feature);

    /// <summary>Asks an agent something in a project, with the model and effort chosen for it there, or in the feature it works in.</summary>
    private Task<AgentResult> Ask(AgentInfo agent, Project p, AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel, string? feature = null)
    {
        var setup = SetupOf(p, feature, agent);
        return Runner(agent).RunAsync(request with { Model = setup.Model, Effort = setup.Effort }, onEvent, cancel);
    }

    private static void KeepSession(WorkTask t, AgentInfo agent, string? session)
    {
        if (session is null) return;
        t.Session = session;
        t.Agent = agent.Id;
    }

    /// <summary>What the agent is working on: task ids, and "about:project:path" for file descriptions.</summary>
    public IReadOnlyCollection<string> Running => _running.Keys;

    /// <summary>Something slow the app is doing, such as cloning or pushing, shown in the top bar.</summary>
    public string? Busy { get; private set; }

    /// <summary>Whether an agent is working in the solution folder itself: for a task begun before tasks had folders of their own.</summary>
    public bool IsRunningIn(string projectId) => _running.Keys.Any(k => Task(k) is { Own: false } t && ProjectOf(t) == projectId && !IsQuestion(t));

    /// <summary>What goes on in a project that its features have to be left alone for, for a message; null when nothing does.</summary>
    private string? AtWork(string projectId, Func<WorkTask, bool>? among = null)
        => D.Tasks.Find(t => ProjectOf(t) == projectId && !IsQuestion(t) && IsBusy(t) && among?.Invoke(t) != false) is not { } t ? null
            : _recording.Contains(t.Id) ? $"“{t.Title}” is being recorded. Wait a moment for it to finish."
            : _closing.Contains(t.Id) ? $"“{t.Title}” {ClosingText(t)}. Wait a moment for it to finish."
            : $"{AgentOf(t).Name} is working on “{(MakerOf(t) ?? t).Title}”. Wait for it to finish, or stop it.";

    /// <summary>The tasks whose edits are being recorded, in the background: some seconds in a large project.</summary>
    private readonly HashSet<string> _recording = new(StringComparer.Ordinal);

    public bool IsRecording(string taskId) => _recording.Contains(taskId);

    /// <summary>The recordings under way: done when none is. The window waits for it before it closes.</summary>
    public Task Recording { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>
    /// Whether the solution folder is in use, by an agent or by a recording: nothing else may change its files then. Tasks
    /// in folders of their own don't use it.
    /// </summary>
    public bool IsInUse(string projectId) => InUse(projectId) is not null;

    /// <summary>What uses the solution folder now, for a message; null when nothing does.</summary>
    private string? InUse(string projectId)
        => IsRunningIn(projectId) ? "An agent is already working in the solution folder. Wait for it to finish, or stop it."
            : Shaping(projectId) ?? (_recording.Select(Task).OfType<WorkTask>().FirstOrDefault(t => !t.Own && ProjectOf(t) == projectId) is { } t ? $"“{t.Title}” is being recorded. Wait a moment for it to finish." : null);

    /// <summary>Whether the project's features are being planned or made, for a message; null when they aren't.</summary>
    private string? Shaping(string projectId)
        => Making && PForm?.ProjectId == projectId ? "The project's features are being made. Wait a moment for it to finish."
            : Planning && PForm?.ProjectId == projectId ? "The agent is planning this project's features. Wait for it to finish, or cancel it."
            : null;

    /// <summary>The key of the agent describing a recording's files.</summary>
    public static string AboutKey(string group) => "about:" + group;

    private void Say(WorkTask t, string who, string text)
        => t.Messages.Add(new Message { Who = who, Text = text, Time = Now });

    /// <summary>Starts a new task: the next chat message starts it.</summary>
    public void ClearTask() => SelectTask(null);

    /// <summary>
    /// Sends a prompt to the agent for the picked task, or starts a task with it (its first line becomes the title). The
    /// agent works in the task's own folder, beside those of other tasks; what it did is recorded when the task is marked
    /// as done.
    /// </summary>
    public Task Send(string? text) => Start(text) ?? System.Threading.Tasks.Task.CompletedTask;

    /// <summary>
    /// Sends a prompt as <see cref="Send"/> does, and returns the agent's run; or null when the prompt was not sent
    /// (the reason is shown as the problem), so the chat keeps what was typed.
    /// </summary>
    /// <param name="note">For a prompt that is the app's own: what the chat shows instead of it.</param>
    public Task? Start(string? text, string? note = null)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (Node(U.Node) is not { } n) return null;
        if (Proj(n.Project) is not { } p || Sol(p.Id) is not { } s) { Fail(ProjectProblem(n.Project) ?? "The project can't be opened."); return null; }
        var task = Task(U.Task);
        if (task is { Done: true }) return null;
        if (task is { Plan: not null }) { Fail("Review this task's plan first: go ahead, do it all here, or cancel it."); return null; }
        if (task is { Queued: not null }) { Fail(QueuedText(task)); return null; }
        if (task is not null && WaitsFor(task) is { } waited) { Fail(HandingText(waited)); return null; }
        if (task is not null && MakerOf(task) is not null) { Fail(AtWork(p.Id, x => x == task)!); return null; }
        if (task is not null && (_recording.Contains(task.Id) || _closing.Contains(task.Id))) { Fail(AtWork(p.Id, x => x == task)!); return null; }
        if (task is not null && _running.ContainsKey(task.Id)) { Fail($"{AgentOf(task).Name} is already working on this task. Wait for it to finish, or stop it."); return null; }
        if (Shaping(p.Id) is { } shaping) { Fail(shaping); return null; }
        // main takes no work: what is typed there is a question about the project.
        if (task is not null ? IsQuestion(task) : n.IsTrunk) return Question(task, n, p, s, text);
        if (task is not null && InPlace(task)) return StartInPlace(task, p, s, text);
        if (task is not null && BusyInChain(task)) return null;

        s.Touch();
        StretchPeriodToNow();
        var isNew = task is null;
        if (task is null)
        {
            D.Tasks.Add(task = new WorkTask { Id = NewId("t-"), Node = n.Id, Title = TitleOf(text), Time = Now });
            U.Task = task.Id;
            U.File = U.Version = U.Compare = null;
        }
        if (note is not null) Say(task, "note", note);
        else
        {
            // The user has a say now: what follows from here is counted anew, and recorded when they say so.
            (task.Asked, task.Auto) = (0, false);
            if (Task(task.AskedBy) is { Handing: { Self: true } h } asker && h.Task == task.Id) asker.Handing = null;
        }
        return Begin(task, p, s, text, plan: isNew, silent: note is not null);
    }

    /// <summary>Has the task's agent work on a prompt. A new task is planned first: where its work belongs among the features (see <see cref="PlanThenRun"/>).</summary>
    /// <param name="silent">Whether the prompt is the app's own, which the chat doesn't show as said by the user.</param>
    private Task<bool> Begin(WorkTask task, Project p, Solution s, string text, bool plan = false, bool silent = false)
    {
        if (!InPlace(task)) task.Own = true;
        _strays.Remove(task.Id);
        if (!silent) Say(task, "you", text);
        var cancel = new CancellationTokenSource();
        _running[task.Id] = cancel;
        JobStarts(task);
        Problem = null;
        Commit();
        return plan ? PlanThenRun(task, p, s, text, cancel) : Run(task, p, s, text, cancel);
    }

    /// <summary>
    /// Sends a prompt of a task that works in the solution folder, since it was begun before tasks had folders of their
    /// own. The folder is switched to its feature first, and only one such task at a time may have edits not recorded yet.
    /// </summary>
    private Task? StartInPlace(WorkTask task, Project p, Solution s, string text)
    {
        if (InUse(p.Id) is { } use) { Fail(use); return null; }
        if (!FolderIsFree(task, p, s)) return null;
        StretchPeriodToNow();
        if (s.IsDirty && p.Editing is null)
            Say(task, "note", $"The folder already had edits not recorded yet ({string.Join(", ", s.DirtyFiles().Take(5))}); they'll be recorded with this task.");
        p.Editing = task.Id;
        return Begin(task, p, s, text);
    }

    /// <summary>Whether a task may use the solution folder, which then holds its feature; says why when it may not.</summary>
    private bool FolderIsFree(WorkTask task, Project p, Solution s)
    {
        s.Touch();
        // The edits not recorded yet belong to another task: only one task at a time may have them.
        if (p.Editing is not null && !s.IsDirty) p.Editing = null;
        if (p.Editing is { } other && other != task.Id && Task(other) is { } owner)
        {
            Fail($"“{owner.Title}” has edits not recorded yet in the solution folder, where this task works too. Mark it as done to record them, or discard them, first.",
                "Open that task", () => { SelectNode(owner.Node); SelectTask(owner.Id); });
            return false;
        }
        var feature = FeatureOf(task);
        if (s.Head == feature) return true;
        if (s.IsDirty && !s.CanCarryTo(feature))
        {
            Fail($"The solution folder has edits not recorded yet in /{s.Head}. Discard them, or record them by finishing their task, before working in /{feature}.",
                "Discard edits…", () => AskDiscardEdits(p.Id));
            return false;
        }
        try { s.Switch(feature); }
        catch (CgException ex) { Fail(ex.Message); return false; }
        return true;
    }

    /// <summary>Has the agent work on a prompt of the task; returns whether it finished without a problem (or being stopped).</summary>
    private async Task<bool> Run(WorkTask task, Project p, Solution s, string text, CancellationTokenSource cancel)
    {
        var ui = SynchronizationContext.Current;
        var agent = AgentOf(task);
        var fresh = task.Session is null;
        // The change it asked for in another feature is made in the folder of that change's own task.
        var also = MakesFor(task);
        var did = false;
        void OnEvent(AgentEvent e) => Post(ui, () =>
        {
            did |= e.Kind is "text" or "tool";
            switch (e.Kind)
            {
                case "session": KeepSession(task, agent, e.Text); break;
                case "text": Say(task, "step", e.Text); break;
                case "tool": Say(task, "tool", also is null ? e.Text : CliAgent.Within(FolderPath(also), e.Text, $"/{FeatureOf(also)}: ")); break;
                case "commands": SetAgentCommands(e.Text); break;
            }
            if (e.Kind == "tool" && _running.ContainsKey(task.Id)) CompareSoon(p.Id, live: true);
            CommitSoon();
        });

        // The agent doesn't wait for this: a publish under way would hold it up.
        KeepTask(p, s, task, start: true);
        AgentResult result;
        try
        {
            if (await Turn(task, cancel.Token))
            {
                await Prepare(task, p, s, cancel.Token);
                if (also is not null) await Prepare(also, p, s, cancel.Token);
            }
            var copy = cancel.IsCancellationRequested ? null : await CopyWithUses(task, p, s);
            var brief = await System.Threading.Tasks.Task.Run(PrepareBrief(task, copy));
            var request = new AgentRequest(WorkFolder(task), WithRejection(task, text), task.Session, p.Commands, AgentMode.Edit, System: brief, Read: copy, Also: also is null ? null : FolderPath(also));
            result = cancel.IsCancellationRequested ? new AgentResult(task.Session, null, "Stopped.") : await Ask(agent, p, request, OnEvent, cancel.Token, FeatureOf(task));
        }
        catch (Exception ex)
        {
            result = new AgentResult(task.Session, null, ex.Message);
        }

        var stopped = cancel.IsCancellationRequested;
        // What the agent changed is looked up before the window shows it, and not on its thread.
        if (task.Own) await LookAt(task);
        else
            try { await System.Threading.Tasks.Task.Run(s.LookAgain); }
            catch (Exception) { /* what reads it next says so; the task has to end either way */ }
        if (also is not null) await LookAt(also);
        _running.Remove(task.Id);
        EndTurn(task);
        cancel.Dispose();
        // A first prompt that failed before it did anything (it isn't signed in, say) doesn't tie the task to the agent.
        if (fresh && !did && result is { Error: not null, Reply: null }) task.Session = task.Agent = null;
        else KeepSession(task, agent, result.Session);
        var ok = result.Error is null && !stopped;
        // It was told now, unless it never got to read it.
        if ((did || result.Error is null) && !text.StartsWith('/')) task.RejectedFor = null;
        var ask = ok && task.Own ? HandOverIn(result.Reply) : null;
        if (result.Reply is { Length: > 0 } whole)
        {
            // What it asks for in another feature is told in a note of its own.
            var reply = ask is var (said, _, _) ? said : whole;
            if (reply.Length > 0) task.Reply = reply;
            // What it said along the way is shown small; its final reply is the answer.
            if (task.Messages.LastOrDefault(m => m.Who is "step" or "claude") is { Who: "step" } last && last.Text.Trim() == whole.Trim())
            {
                if (reply.Length > 0) (last.Who, last.Text) = ("claude", reply);
                else task.Messages.Remove(last);
            }
            else if (reply.Length > 0) Say(task, "claude", reply);
        }
        if (result.Error is { } error) Say(task, "error", error);
        if (ok) _troubled.Remove(task.Id);
        else _troubled.Add(task.Id);
        var (made, answer) = ok ? TakeRequest(task, ask, p, s) : (null, null);
        if (p.Editing == task.Id && !s.IsDirty) p.Editing = null;
        // Show the first file it changed, if nothing was picked.
        if (U.Task == task.Id && U.File is null) U.File = FilesOf(task).FirstOrDefault()?.Path;
        // It isn't over while it waits for another feature, or goes on by itself.
        if (!IsHanding(task) && answer is null) JobEnds(task, stopped ? null : result.Error is null ? JobEnd.Finished : JobEnd.Problem);
        Commit();
        KeepTask(p, s, task);
        var goesOn = GoOn(task, ok, made, answer, p, s);
        NextAsked(p.Id, but: task);
        return await goesOn;
    }

    /// <summary>Where the copies for agents to read go: beside the app's own data, outside every project.</summary>
    private string CopyFolder(string projectId, string of) => Path.Combine(DataFolder, "reading", $"{projectId}-{of.Replace('/', '+')}".Replace(':', '-'));

    /// <summary>
    /// The folder holds only the task's feature and those it is in, not the code of the features it uses. When it uses
    /// any, this writes a copy with them all in it, for the agent to read, and returns where; null when it uses none.
    /// </summary>
    private async Task<string?> CopyWithUses(WorkTask t, Project p, Solution s)
    {
        if (Safely(() => AllUses(s, FeatureOf(t)).Count, 0) == 0 && AskedOf(t).Count == 0) return null;
        // One for each feature: tasks in several may be at work.
        var folder = CopyFolder(p.Id, FeatureOf(t));
        try
        {
            await System.Threading.Tasks.Task.Run(() => s.Export(folder, FeatureOf(t)));
            return folder;
        }
        catch (Exception ex) when (ex is CgException or IOException or UnauthorizedAccessException)
        {
            Say(t, "note", $"{AgentOf(t).Name} works without seeing the code of the features this one uses: {ex.Message}");
            return null;
        }
    }

    /// <summary>The features that changes this task asked for were recorded in. One it is in isn't among those it uses, and its folder has the change only once its own edits are recorded.</summary>
    private List<string> AskedOf(WorkTask t)
        => D.Tasks.Where(x => x.AskedBy == t.Id && x.Recordings.Count > 0).Select(FeatureOf).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>What a feature uses, itself and through the features it is in and those it uses, all the way down.</summary>
    private static List<string> AllUses(Solution s, string feature)
        => Brings(s, [feature]).Where(f => !feature.StartsWith(f + "/", StringComparison.Ordinal)).ToList();

    /// <summary>Stops the agent working on a task (or on a file description).</summary>
    public void Stop(string key)
    {
        if (_running.TryGetValue(key, out var c)) c.Cancel();
    }

    /// <summary>
    /// Marks a task as done: records its edits into its feature with the task's title as the intent, and has the agent
    /// describe the files it created or changed. Pushing to GitHub is a separate step (<see cref="PushTask"/>). A task
    /// can't be done while one of its sub-tasks is open. Marking it as not done again lets it take more prompts; the next completion adds a
    /// second recording.
    /// </summary>
    /// <param name="strays">Where edits go that are in files of other features: "move" (to those) or "here"; null to ask.</param>
    public async Task ToggleDone(string id, string? strays = null)
    {
        if (Task(id) is not { } t) return;
        if (MakerOf(t) is not null) { Fail(AtWork(ProjectOf(t), x => x == t)!); return; }
        if (_running.ContainsKey(id)) { Fail(AgentOf(t).Name + " is working on this task. Wait for it to finish, or stop it."); return; }
        if (_recording.Contains(id) || _closing.Contains(id)) return;   // already on its way
        if (IsBuilding(t) && !_recordingPart.Contains(id))
        {
            Fail("Its plan is building now: each part is marked as done when the agent finishes it. Wait for the plan to finish (or stop it) before marking its tasks as done or not done.");
            return;
        }
        var p = Proj(ProjectOf(t));
        var s = Sol(ProjectOf(t));

        if (t.Rejected) { await TakeUp(t); return; }
        if (t.Done)
        {
            if (Task(t.Parent) is { } above && SubTaskRefused(above, "reopening its sub-task")) return;
            // Reopened: so are the tasks above it, which are no longer complete.
            foreach (var x in TaskChain(t).Where(x => x.Done)) Open(x);
            Say(t, "note", "Marked as not done. Its next completion records what it changes as a new recording.");
            Commit();
            return;
        }

        var open = TaskSubtree(id).Skip(1).Select(Task).OfType<WorkTask>().Where(x => !x.Done).ToList();
        if (open.Count > 0)
        {
            Fail($"{Plural(open.Count, "sub-task is", "sub-tasks are")} not done yet: {string.Join(", ", open.Select(x => "“" + x.Title + "”"))}.");
            return;
        }
        if (WaitsFor(t) is { } waited) { Fail(HandingText(waited)); return; }
        if (t is { AskedBy: not null, Queued: not null }) { Fail(QueuedText(t)); return; }
        if (p is null || s is null) { Fail(ProjectProblem(ProjectOf(t)) ?? "The project can't be opened."); return; }

        Recording? rec = null;
        var folder = FolderOf(t);
        if (t.Base is not null && folder is null)
        {
            var lost = t.Edited;
            DropFolder(t);
            Commit();
            if (lost) { Fail("This task's folder is not there any more, and the edits in it that weren't recorded are gone with it. Prompt the task again to redo them, or mark it as done as it is."); return; }
        }
        if (folder is not null && strays != "here" && !_recordingPart.Contains(id) && FindStrays(t, folder, s) is { Count: > 0 } elsewhere)
        {
            if (strays is null) { AskStrays(t, elsewhere); return; }
            if (!await MoveStrays(t, folder, elsewhere, p, s)) return;
        }
        if (_strays.Remove(id)) Problem = null;
        if (folder is not null || p.Editing == id)
        {
            List<string> clashing = [];
            // Not on the window's thread: checking and recording a large project takes some seconds. Until it is done,
            // the task's files are left alone, and so is the task.
            var (notes, reply) = (NotesOf(t, start: true)!, t.Reply);
            // Asynchronously: whoever waits goes on once the task has its recording and is saved.
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Recording = System.Threading.Tasks.Task.WhenAll(Recording, finished.Task);
            _recording.Add(id);
            JobStarts(t);
            try
            {
                Commit();
                var follow = MayFollow(t);
                var recorded = await System.Threading.Tasks.Task.Run(() => folder is null ? s.Record(notes, reply) : s.RecordFrom(folder, notes, reply, follow));
                if (recorded?.Id is { } cg && t.Cg != cg) (t.Cg, t.CgTitle) = (cg, notes.Title);
                clashing = recorded?.Clashing ?? [];
                if (folder is not null) (t.Base, t.Edited) = (folder.Commit, clashing.Count > 0);
                if (recorded is { Files: var files, Result: { Changes.Count: > 0 } result })
                {
                    rec = new Recording { Group = result.Changes[0].Group, Time = Now, Reply = reply };
                    t.Recordings.Add(rec);
                    Say(t, "note", RecordedNote + $"{Plural(result.Changes.Count, "change")} to {Plural(files, "file")} in /{FeatureOf(t)}."
                                   + (result.Linked.Count > 0 ? $" It uses other features' work: {string.Join("; ", result.Linked)}." : "")
                                   + (result.Clashes.Count > 0 ? $" Check these, they no longer fit together: {string.Join("; ", result.Clashes)}." : "")
                                   + (result.Drift.Count > 0 ? " " + string.Join(" ", result.Drift) : "")
                                   + (folder is not null && s.Head != FeatureOf(t) ? $" The solution folder has the files of /{s.Head}: /folder show puts these there." : "")
                                   + (p.Remote is not null ? " Push the task to send it to GitHub." : ""));
                }
            }
            catch (Exception ex) when (IsTrouble(ex))
            {
                _recording.Remove(id);
                t.Auto = false;
                Say(t, "error", "Not recorded: " + ex.Message);
                JobEnds(t, JobEnd.Problem);
                Stuck(t);
                if (Safely(() => folder?.Marked() ?? [], []) is { Count: > 0 } marked)
                    Fail($"{ex.Message} Prompt {AgentOf(t).Name} to put them together, or do it in the task's folder, then mark the task as done again.",
                        $"Ask {AgentOf(t).Name}", () => { if (!IsBusy(t) && !t.Done) _ = AskToCombine(t, p, s, marked); });
                else if (folder is not null && s.Head == FeatureOf(t) && Safely(() => s.IsDirty, false)) Fail(ex.Message, "Discard them…", () => AskDiscardEdits(p.Id));
                else Fail(ex.Message);
                return;
            }
            finally
            {
                _recording.Remove(id);
                finished.SetResult();
            }
            if (folder is null) p.Editing = null;
            if (clashing.Count > 0)
            {
                t.Auto = false;
                Stuck(t);
                await PutTogether(t, p, s, clashing);
                return;
            }
        }
        (t.Done, t.Auto, t.RejectedFor) = (true, false, null);
        if (t.Handing is not null) t.Handing = null;   // it made a change elsewhere itself, which stays a task of its own
        JobEnds(t, rec is null ? null : JobEnd.Recorded);
        if (U.Task == id) U.Version = U.Compare = null;
        Commit();
        if (rec is not null) CheckAfter(t, p);
        var handedBack = t.AskedBy is null ? Done : HandBack(t, rec is not null, p, s);
        NextAsked(p.Id);

        if (rec is not null && p.Remote is null)
        {
            Say(t, "note", "No GitHub repository is set for this project, so the recording stays in this folder.");
            Commit();
        }
        // The agent describes the files the recording created or changed.
        if (rec is not null)
        {
            await DescribeRecording(t, p, s, rec);
            KeepTask(p, s, t);
        }
        // Its folder was needed until now: the agent finds their conversation only there. Reopened meanwhile, it keeps it.
        if (t is { Done: true, Base: not null } && !IsBusy(t))
        {
            DropFolder(t);
            Commit();
        }
        await handedBack;
        // A plan that waited for this goes on.
        await GoOnWithPlan(t);
    }

    /// <summary>The schema of the agent's answer when it describes a recording's files.</summary>
    public const string AboutSchema = """
        {"type":"object","properties":{"files":{"type":"array","items":{"type":"object",
        "properties":{"path":{"type":"string"},"about":{"type":["string","null"]}},"required":["path","about"]}},"note":{"type":["string","null"]}},"required":["files"]}
        """;

    /// <summary>
    /// After a recording, asks the agent (reading only, in a copy of the task's session, so it knows what it did) what
    /// each file the recording created or changed is for. A file that had a description keeps it unless its purpose or
    /// behaviour changed. The answers are kept with the recording, as "About this file" from that version on.
    /// </summary>
    private async Task DescribeRecording(WorkTask t, Project p, Solution s, Recording rec)
    {
        List<(string Path, string Act, string? Was)> files;
        var said = SaidHere();
        try
        {
            files = await System.Threading.Tasks.Task.Run(() =>
            {
                var changes = s.Group(rec.Group);
                var before = s.SetAt(changes[0], including: false);
                return s.ActsOf(changes).Where(a => a.Value != "D").OrderBy(a => a.Key, StringComparer.Ordinal)
                    .Select(a => (a.Key, a.Value, AboutIn(s, before, a.Key, said))).ToList();
            });
        }
        catch (Exception e) when (e is CgException or IOException) { return; }
        if (files.Count == 0) return;

        var prompt = new StringBuilder()
            .AppendLine("The task's changes were just recorded. For each file below, write \"About this file\": what the file is for and how it does it, in one to three short sentences of Markdown, no heading.")
            .AppendLine("For a file that already has a description, return null unless the file's purpose or behaviour changed; then return the new description.")
            .AppendLine();
        foreach (var (path, act, was) in files)
            prompt.AppendLine($"- `{path}` ({(act == "A" ? "created" : "changed")}): " + (was is null ? "no description yet" : "current description: " + OneLine(was, 600)));
        var feature = FeatureOf(t);
        prompt.AppendLine().AppendLine($"Also give a \"note\" for whoever works in /{feature} next: something you found that they should know and that neither the code nor these descriptions say, such as why something is done the way it is, or a trap. " +
                                       "One or two sentences. Most work leaves nothing of the kind: null then.");
        if (NotesFor(p, feature).Take(20).ToList() is { Count: > 0 } known) prompt.AppendLine("Noted already: " + string.Join(" ", known.Select(x => "- " + x.Note)));
        prompt.AppendLine().Append("""Reply with JSON only: {"files":[{"path":"...","about":"... or null"}],"note":null}""");

        var agent = AgentOf(t);
        var key = AboutKey(rec.Group);
        var cancel = new CancellationTokenSource();
        _running[key] = cancel;
        Commit();
        AgentResult result;
        try
        {
            result = await Ask(agent, p, new AgentRequest(WorkFolder(t), prompt.ToString(), t.Session, [], AgentMode.ReadOnly,
                Fork: t.Session is not null, Schema: AboutSchema), _ => { }, cancel.Token, feature);
        }
        catch (Exception ex)
        {
            result = new AgentResult(null, null, ex.Message);
        }
        _running.Remove(key);
        cancel.Dispose();
        var answers = result.Error is null ? ParseAbout(result.Reply) : null;
        if (answers is null)
            Problem = new Problem(agent.Name + " couldn't describe the files “" + t.Title + "” changed: " + (result.Error ?? "its answer wasn't readable."));
        else
            foreach (var (path, _, _) in files)
                if (answers.GetValueOrDefault(path) is { Length: > 0 } about) rec.About[path] = about.Trim();
        if (answers is not null && ParseNote(result.Reply) is { } note && Sol(p.Id)?.HasFeature(FeatureOf(t)) == true && AddNote(p, FeatureOf(t), note))
            Say(t, "note", $"Noted for later work in /{FeatureOf(t)}: {OneLine(note, NoteLimit)} (/feature note lists the notes and takes one away)");
        Commit();
    }

    /// <summary>What the agent wants whoever works in the feature next to know; null when it is nothing.</summary>
    public static string? ParseNote(string? reply)
    {
        if (reply is null) return null;
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a < 0 || b < a) return null;
        try
        {
            using var doc = JsonDocument.Parse(reply[a..(b + 1)]);
            return doc.RootElement.TryGetProperty("note", out var note) && note.ValueKind == JsonValueKind.String && note.GetString()!.Trim() is { Length: > 0 } text && text != "null" ? text : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The agent's descriptions: path → text, or null to keep the old one. Null when the answer isn't JSON.</summary>
    public static Dictionary<string, string?>? ParseAbout(string? reply)
    {
        if (reply is null) return null;
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a < 0 || b < a) return null;
        try
        {
            using var doc = JsonDocument.Parse(reply[a..(b + 1)]);
            if (!doc.RootElement.TryGetProperty("files", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var answers = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (var item in list.EnumerateArray())
                if (item.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String)
                    answers[path.GetString()!.Trim('`')] = item.TryGetProperty("about", out var about) && about.ValueKind == JsonValueKind.String ? about.GetString() : null;
            return answers;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// What goes with every prompt of a task (added to the agent's system prompt), so it starts from what is known
    /// instead of exploring the solution again: the task's feature, the work already recorded in it and in the features
    /// it builds on, what the feature's files are for, and how to reply.
    /// </summary>
    /// <param name="copy">Where the feature is together with everything it uses, for the agent to read.</param>
    public string Brief(WorkTask t, string? copy = null) => PrepareBrief(t, copy)();

    /// <summary>
    /// The <see cref="Brief"/> in two steps. What the app itself knows is taken now, on the window's thread, which changes
    /// it. What is returned reads the rest from the repository and may run on another: that takes a while in a large project.
    /// </summary>
    private Func<string> PrepareBrief(WorkTask t, string? copy)
    {
        var feature = FeatureOf(t);
        var s = Sol(ProjectOf(t));
        var project = D.Tasks.Where(x => x.Recordings.Count > 0 && ProjectOf(x) == ProjectOf(t)).ToList();
        var top = new StringBuilder();
        top.AppendLine($"You are working on the task “{t.Title}” in the feature /{feature} of this solution. The folder holds that feature's own files, on the solution's original code."
                       + (t.Own ? " It is a copy for this task alone: work only in it. Other tasks may be at work in copies of their own, and what each did is put together when it is recorded." : ""));
        if (t.Parent is not null && Task(t.Parent) is { } parent) top.AppendLine($"It is a sub-task of “{parent.Title}”.");
        var rejected = RejectedParts(t);
        if (t.PartOf is not null && Task(t.PartOf) is { } whole)
        {
            var asked = whole.Messages.FirstOrDefault(m => m.Who == "you")?.Text ?? whole.Title;
            top.AppendLine($"It is one part of the task “{whole.Title}” (in /{FeatureOf(whole)}), whose work was split between the features it belongs in. " +
                           "Build only this part, so the other parts can use it.")
               .AppendLine($"The whole task: {OneLine(asked, 600)}");
            var others = (whole.Parts ?? []).Where(x => x.Task != t.Id && x.Work.Length > 0 && !rejected.Exists(r => r.Id == x.Task)).ToList();
            if (others.Count > 0) top.AppendLine("The other parts, some of which may be built at the same time by others, in folders of their own: " + string.Join(" ", others.Select(x => $"/{x.Feature}: {OneLine(x.Work, 200)}")));
        }
        if (rejected.Count > 0)
            top.AppendLine($"The user rejected {(rejected.Count == 1 ? "a part" : "parts")} of the plan for this work, so nothing of it is there: "
                           + string.Join(" ", rejected.Select(x => $"“{x.Title}” in /{FeatureOf(x)}{Saying(x)}.")) + " " + NotAnotherWay);
        if (Task(t.AskedBy) is { } asker)
            top.AppendLine($"The task “{asker.Title}” in /{FeatureOf(asker)} needs this change, and waits for it. Do only what is asked, as small as it can be, so that what is there keeps working. " +
                           "If it isn't needed or shouldn't be done that way, change nothing and say why. Your reply goes to whoever works there: say the names to use, and how." +
                           Beside(InTheWay(t)));
        var project_ = Proj(ProjectOf(t));
        var notes = project_ is null ? [] : NotesFor(project_, feature);
        var (whatFor, whose) = (new Dictionary<string, string>(project_?.Purposes ?? []), (project_?.Files ?? []).ToDictionary(x => x.Key, x => x.Value.ToList()));
        var brought = AskedOf(t);
        var used = t.Uses.Select(u => (Feature: u, Built: project.Where(x => FeatureOf(x) == u).OrderByDescending(x => x.Recordings[^1].Time).Select(Finished).ToList())).ToList();
        var rejectedIn = rejected.Select(FeatureOf).ToHashSet(StringComparer.Ordinal);
        var purposes = Chain(t.Node).Select(n => (n.Feature, Purpose: PurposeOf(n))).Where(x => x.Purpose is not null).ToList();
        var segments = feature.Split('/');
        var chain = Enumerable.Range(1, segments.Length).Select(n => string.Join('/', segments[..n])).ToHashSet();
        var done = project.Where(x => x.Id != t.Id && chain.Contains(FeatureOf(x))).OrderByDescending(x => x.Recordings[^1].Time).Select(Finished).ToList();
        var said = SaidHere();
        var theirs = Proj(ProjectOf(t)) is { } own && own.Files.GetValueOrDefault(feature) is { Count: > 0 } mine ? mine.ToList() : [];
        var near = Proj(ProjectOf(t))?.Links.GetValueOrDefault(feature)?.Select(u => (Feature: u, Files: Proj(ProjectOf(t))!.Files.GetValueOrDefault(u, []).ToList())).Where(x => x.Files.Count > 0).ToList() ?? [];
        // The files described last come first, so that they are the ones that fit.
        var lately = project.Where(x => chain.Contains(FeatureOf(x))).SelectMany(x => x.Recordings).OrderByDescending(r => r.Time).SelectMany(r => r.About.Keys)
            .Distinct(StringComparer.Ordinal).Select((path, i) => (path, i)).ToDictionary(x => x.path, x => x.i, StringComparer.Ordinal);

        return () =>
        {
            // What matters most comes first: the brief has a limit, and what doesn't fit is the oldest work.
            var sb = new StringBuilder().Append(top);
            sb.AppendLine().AppendLine(LayoutRule);
            sb.AppendLine().AppendLine("Keep replies short: a sentence or two on what you changed, or one short question if you need an answer. " +
                                       "Don't narrate what you are about to do or what you read, and don't repeat the request.");
            var about = s is null ? [] : Safely(() =>
            {
                // Only the files something was said about: a large project has thousands of others.
                var described = s.DescribedFiles().Concat(said.Values.SelectMany(x => x.About.Keys)).ToHashSet(StringComparer.Ordinal);
                if (described.Count == 0) return [];
                var set = s.SetOf(feature);
                return s.FilesOf(feature).Where(described.Contains).Select(path => (Path: path, Text: AboutIn(s, set, path, said))).Where(x => x.Text is not null)
                    .OrderBy(x => lately.GetValueOrDefault(x.Path, int.MaxValue)).ToList();
            }, []);
            if (s is not null && (done.Count > 0 || about.Count > 0))
                sb.AppendLine().AppendLine("What is already there is described below. Start from that instead of exploring the solution again; open a file only when you need its details.");
            if (copy is not null && s is not null)
                sb.AppendLine().AppendLine($"The code of the features this one uses ({string.Join(", ", Safely(() => AllUses(s, feature), []).Union(brought).Select(f => "/" + f))}) is not in the folder you work in. " +
                                           $"A copy of the solution with all of it is in {copy}: read it there for the names, paths and types to use, as they are there. " +
                                           "Don't change anything in that copy, and don't copy its files or stand-ins for them into this folder: they are put together when the solution is released. " +
                                           "So this folder may not build on its own, and that is expected.");
            if (purposes.Count > 0)
            {
                sb.AppendLine().AppendLine("What the feature and the features it builds on are for:");
                foreach (var (f, purpose) in purposes) sb.AppendLine($"- /{f}: {OneLine(purpose!, 600)}");
            }
            if (notes.Count > 0)
            {
                sb.AppendLine().AppendLine("Notes from earlier work, for whoever works here:");
                AppendFitting(sb, notes.Select(x => "- " + (x.Feature == feature ? "" : $"(/{x.Feature}) ") + x.Note), 2_500, n => $"- and {Plural(n, "older note")}.");
            }
            if (t.Own && s is not null && Safely(() => OthersFor(s, feature, whatFor, whose), null) is { } others) sb.AppendLine().AppendLine(others);
            if (theirs.Count > 0)
            {
                sb.AppendLine().AppendLine("The solution's original code that belongs to this feature: look here first, and elsewhere only when this isn't enough.");
                AppendFitting(sb, theirs.Select(x => "- " + x), 3_000, n => $"- and {Plural(n, "more")}.");
            }
            if (near.Count > 0)
            {
                sb.AppendLine().AppendLine("That code uses the original code of these features, which is in your folder too:");
                AppendFitting(sb, near.Select(x => $"- /{x.Feature}: {Some(x.Files)}"), 2_000, n => $"- and {Plural(n, "more feature")}.");
            }
            // A feature that was to be made by a part the user rejected has nothing to build on.
            if (s is not null) used.RemoveAll(x => rejectedIn.Contains(x.Feature) && x.Built.Count == 0 && Safely(() => s.OwnFiles(x.Feature).Count == 0, false));
            if (used.Count > 0)
            {
                sb.AppendLine().AppendLine("This feature uses the features below: build on their work rather than writing your own.");
                AppendFitting(sb, used.Select(x =>
                {
                    var files = s is null ? [] : Safely(() => s.ActsOf(x.Built.SelectMany(b => b.Groups).SelectMany(s.Group)).Keys.ToList(), []);
                    return $"- /{x.Feature}" + (x.Built.Count > 0 ? ": " + OneLine(string.Join(" ", x.Built.Select(b => $"“{b.Title}”. {OneLine(b.Reply, 300)}")), 1_200) : "")
                           + (files.Count > 0 ? $" Files: {Some(files)}." : "");
                }), 4_000, n => $"- and {Plural(n, "more feature")}.");
            }
            if (about.Count > 0)
            {
                sb.AppendLine().AppendLine("What the feature's files are for:");
                // At most half of what is left: the other half is for the work.
                AppendFitting(sb, about.Select(x => $"- {x.Path}: {OneLine(x.Text!, 300)}"), (BriefLimit - sb.Length) / 2, n => $"- and {Plural(n, "more file")} with a description.");
            }
            if (s is not null && done.Count > 0)
            {
                sb.AppendLine().AppendLine("Work already recorded in this feature and the features it builds on, newest first:");
                // The newest in full; then, so that more of it fits, the titles only.
                var titles = done.Select(x => $"- /{x.Feature}: “{x.Title}”.").ToList();
                var room = BriefLimit - sb.Length;
                var older = titles.Sum(x => x.Length + Environment.NewLine.Length);
                var full = 0;
                for (var used = 0; full < done.Count; full++)
                {
                    var x = done[full];
                    var acts = Safely(() => s.ActsOf(x.Groups.SelectMany(s.Group)), []);
                    var line = $"{titles[full]} {OneLine(x.Reply, 300)}"
                               + (acts.Count > 0 ? $" Files: {Some(acts.Select(a => $"{a.Key} ({(a.Value == "A" ? "created" : a.Value == "D" ? "deleted" : "changed")})").ToList())}." : "");
                    older -= titles[full].Length + Environment.NewLine.Length;
                    used += line.Length + Environment.NewLine.Length;
                    if (used + Math.Min(older, room * 2 / 5) > room) break;
                    sb.AppendLine(line);
                }
                AppendFitting(sb, titles.Skip(full), BriefLimit - sb.Length, n => $"- and {Plural(n, "older task")}.");
            }
            var brief = sb.ToString().TrimEnd();
            return brief.Length <= BriefLimit ? brief : brief[..BriefLimit];
        };

        static string Some(List<string> files) => string.Join(", ", files.Take(20)) + (files.Count > 20 ? $" and {files.Count - 20} more" : "");

        (string Feature, string Title, string Reply, List<string> Groups) Finished(WorkTask x)
            => (FeatureOf(x), x.Title, x.Recordings[^1].Reply ?? "", x.Recordings.Select(r => r.Group).ToList());
    }

    /// <summary>How long a brief may be: some agents get it on their command line.</summary>
    public const int BriefLimit = 16_000;

    /// <summary>Adds the lines that fit in <paramref name="room"/> characters, whole, and how many were left out.</summary>
    private static void AppendFitting(StringBuilder sb, IEnumerable<string> lines, int room, Func<int, string> left)
    {
        const int forLeft = 60;
        var all = lines.ToList();
        var shown = 0;
        for (var used = 0; shown < all.Count; shown++)
        {
            used += all[shown].Length + Environment.NewLine.Length;
            if (used > room - (shown == all.Count - 1 ? 0 : forLeft)) break;
            sb.AppendLine(all[shown]);
        }
        if (shown < all.Count) sb.AppendLine(left(all.Count - shown));
    }

    /// <summary>Text on one line, cut to a length.</summary>
    private static string OneLine(string text, int max)
    {
        var line = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>Runs slow work off the UI thread, then <paramref name="done"/> on it; a failure is shown as a problem.</summary>
    private async void Background<T>(Func<T> work, Action<T> done)
    {
        try
        {
            var value = await System.Threading.Tasks.Task.Run(work);
            done(value);
        }
        catch (Exception ex)
        {
            Busy = null;
            Fail(ex.Message);
        }
    }

    private static void Post(SynchronizationContext? ui, Action action)
    {
        if (ui is null || SynchronizationContext.Current == ui) action();
        else ui.Post(_ => action(), null);
    }
}
