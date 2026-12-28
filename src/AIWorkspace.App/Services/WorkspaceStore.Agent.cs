using System.Text;
using System.Text.Json;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

// Tasks at work: prompts go to the agent in the solution folder; completing a task records its edits into the
// task's feature with ChangeGraph and pushes them; once every task of a feature is done, the feature is published.
public sealed partial class WorkspaceStore
{
    private readonly Dictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);

    // ---------- which agent ----------

    /// <summary>The agent a project's new tasks work with.</summary>
    public static AgentInfo AgentOf(Project? p) => Agents.Of(p?.Agent);

    /// <summary>
    /// The agent a task works with: the one whose session it has, since no other can continue it; before its first
    /// prompt has run, its project's.
    /// </summary>
    public AgentInfo AgentOf(WorkTask t) => t.Session is null ? AgentOf(Proj(ProjectOf(t))) : Agents.Of(t.Agent);

    /// <summary>The picked task's agent, else the picked project's.</summary>
    public AgentInfo CurrentAgent => Task(U.Task) is { } t ? AgentOf(t) : AgentOf(Proj(U.Project));

    /// <summary>Asks an agent something in a project, with the model and effort chosen for it there.</summary>
    private Task<AgentResult> Ask(AgentInfo agent, Project p, AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        var setup = p.AgentSetups.GetValueOrDefault(agent.Id) ?? new AgentSetup();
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

    /// <summary>Whether the agent is working in the project's folder.</summary>
    public bool IsRunningIn(string projectId) => _running.Keys.Any(k => Task(k) is { } t && ProjectOf(t) == projectId);

    /// <summary>The key of the agent describing a recording's files.</summary>
    public static string AboutKey(string group) => "about:" + group;

    private void Say(WorkTask t, string who, string text)
        => t.Messages.Add(new Message { Who = who, Text = text, Time = Now });

    /// <summary>Starts a new task: the next chat message starts it.</summary>
    public void ClearTask() => SelectTask(null);

    /// <summary>
    /// Sends a prompt to the agent for the picked task, or starts a task with it (its first line becomes the title).
    /// The solution folder is switched to the task's feature first. Only one task at a time may have edits that are
    /// not recorded yet: those are recorded when that task is marked as done.
    /// </summary>
    public Task Send(string? text) => Start(text) ?? System.Threading.Tasks.Task.CompletedTask;

    /// <summary>
    /// Sends a prompt as <see cref="Send"/> does, and returns the agent's run; or null when the prompt was not sent
    /// (the reason is shown as the problem), so the chat keeps what was typed.
    /// </summary>
    public Task? Start(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (Node(U.Node) is not { } n) return null;
        if (n.IsTrunk && Task(U.Task) is null)
        {
            Fail($"/{n.Feature} only holds the releases: work goes in a feature. Pick one, or add one.", "Add a feature", () => BeginEdit(new InlineEdit('n', true, Parent: n.Id)));
            return null;
        }
        if (Proj(n.Project) is not { } p || Sol(p.Id) is not { } s) { Fail(ProjectProblem(n.Project) ?? "The project can't be opened."); return null; }
        if (Task(U.Task) is { Done: true }) return null;
        if (Task(U.Task) is { Plan: not null }) { Fail("Review this task's plan first: go ahead, do it all here, or cancel it."); return null; }
        if (Task(U.Task) is { Queued: not null }) { Fail("This task waits for its turn in the plan."); return null; }
        if (IsRunningIn(p.Id)) { Fail("The agent is already working in this solution. Wait for it to finish, or stop it."); return null; }

        s.Touch();
        // The edits not recorded yet belong to another task: only one task at a time may have them.
        if (p.Editing is { } editing && !s.IsDirty) p.Editing = null;
        var task = Task(U.Task);
        if (p.Editing is { } other && other != task?.Id && Task(other) is { } owner)
        {
            Fail($"“{owner.Title}” has edits not recorded yet. Mark it as done to record them, or discard them, before prompting another task.",
                "Open that task", () => { SelectNode(owner.Node); SelectTask(owner.Id); });
            return null;
        }
        var feature = task is null ? n.Feature : FeatureOf(task);
        if (s.Head != feature)
        {
            if (s.IsDirty && !s.CanCarryTo(feature))
            {
                Fail($"The folder has edits not recorded yet in /{s.Head}. Discard them, or record them by finishing their task, before working in /{feature}.",
                    "Discard edits…", () => AskDiscardEdits(p.Id));
                return null;
            }
            try { s.Switch(feature); }
            catch (CgException ex) { Fail(ex.Message); return null; }
        }

        StretchPeriodToNow();
        var isNew = task is null;
        if (task is null)
        {
            var title = text.Split('\n')[0].Trim();
            if (title.Length > 80) title = title[..77].TrimEnd() + "…";
            task = new WorkTask { Id = NewId("t-"), Node = n.Id, Title = title, Time = Now };
            D.Tasks.Add(task);
            U.Task = task.Id;
            U.File = U.Version = U.Compare = null;
        }
        if (s.IsDirty && p.Editing is null)
            Say(task, "note", $"The folder already had edits not recorded yet ({string.Join(", ", s.DirtyFiles().Take(5))}); they'll be recorded with this task.");
        Say(task, "you", text);
        p.Editing = task.Id;
        var cancel = new CancellationTokenSource();
        _running[task.Id] = cancel;
        Problem = null;
        Commit();
        // A new task is planned first: where its work belongs among the features (see PlanThenRun).
        return isNew ? PlanThenRun(task, p, s, text, cancel) : Run(task, p, s, text, cancel);
    }

    /// <summary>Has the agent work on a prompt of the task; returns whether it finished without a problem (or being stopped).</summary>
    private async Task<bool> Run(WorkTask task, Project p, Solution s, string text, CancellationTokenSource cancel)
    {
        var ui = SynchronizationContext.Current;
        var agent = AgentOf(task);
        var fresh = task.Session is null;
        var did = false;
        void OnEvent(AgentEvent e) => Post(ui, () =>
        {
            did |= e.Kind is "text" or "tool";
            switch (e.Kind)
            {
                case "session": KeepSession(task, agent, e.Text); break;
                case "text": Say(task, "step", e.Text); break;
                case "tool": Say(task, "tool", e.Text); break;
                case "commands": SetAgentCommands(e.Text); break;
            }
            Commit();
        });

        // The agent doesn't wait for this: a publish under way would hold it up.
        KeepTask(p, s, task, start: true);
        AgentResult result;
        try
        {
            var copy = await CopyWithUses(task, p, s);
            var brief = await System.Threading.Tasks.Task.Run(PrepareBrief(task, copy));
            var request = new AgentRequest(p.Folder, text, task.Session, p.Commands, AgentMode.Edit, System: brief, Read: copy);
            result = cancel.IsCancellationRequested ? new AgentResult(task.Session, null, "Stopped.") : await Ask(agent, p, request, OnEvent, cancel.Token);
        }
        catch (Exception ex)
        {
            result = new AgentResult(task.Session, null, ex.Message);
        }

        var stopped = cancel.IsCancellationRequested;
        // What the agent changed is looked up before the window shows it, and not on its thread.
        try { await System.Threading.Tasks.Task.Run(s.LookAgain); }
        catch (Exception) { /* what reads it next says so; the task has to end either way */ }
        _running.Remove(task.Id);
        cancel.Dispose();
        // A first prompt that failed before it did anything (it isn't signed in, say) doesn't tie the task to the agent.
        if (fresh && !did && result is { Error: not null, Reply: null }) task.Session = task.Agent = null;
        else KeepSession(task, agent, result.Session);
        if (result.Reply is { Length: > 0 } reply)
        {
            task.Reply = reply;
            // What it said along the way is shown small; its final reply is the answer.
            if (task.Messages.LastOrDefault(m => m.Who is "step" or "claude") is { Who: "step" } last && last.Text.Trim() == reply.Trim()) last.Who = "claude";
            else Say(task, "claude", reply);
        }
        if (result.Error is { } error) Say(task, "error", error);
        if (!s.IsDirty && p.Editing == task.Id) p.Editing = null;
        // Show the first file it changed, if nothing was picked.
        if (U.Task == task.Id && U.File is null) U.File = FilesOf(task).FirstOrDefault()?.Path;
        Commit();
        KeepTask(p, s, task);
        return result.Error is null && !stopped;
    }

    /// <summary>Where the copies for agents to read go: beside the app's own data, outside every project.</summary>
    private string CopyFolder(string projectId) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_file))!, "reading", projectId.Replace(':', '-'));

    /// <summary>
    /// The folder holds only the task's feature and those it is in, not the code of the features it uses. When it uses
    /// any, this writes a copy with them all in it, for the agent to read, and returns where; null when it uses none.
    /// </summary>
    private async Task<string?> CopyWithUses(WorkTask t, Project p, Solution s)
    {
        if (Safely(() => AllUses(s, FeatureOf(t)).Count, 0) == 0) return null;
        var folder = CopyFolder(p.Id);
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
    public async Task ToggleDone(string id)
    {
        if (Task(id) is not { } t) return;
        if (_running.ContainsKey(id)) { Fail(AgentOf(t).Name + " is working on this task. Wait for it to finish, or stop it."); return; }
        if (IsBuilding(t) && !_recordingPart.Contains(id))
        {
            Fail("Its plan is building now: each part is marked as done when the agent finishes it. Wait for the plan to finish (or stop it) before marking its tasks as done or not done.");
            return;
        }
        var p = Proj(ProjectOf(t));
        var s = Sol(ProjectOf(t));

        if (t.Done)
        {
            if (Task(t.Parent) is { } above && SubTaskRefused(above, "reopening its sub-task")) return;
            // Reopened: so are the tasks above it, which are no longer complete.
            foreach (var x in TaskChain(t).Where(x => x.Done)) x.Done = false;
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
        if (p is null || s is null) { Fail(ProjectProblem(ProjectOf(t)) ?? "The project can't be opened."); return; }

        s.Touch();
        Recording? rec = null;
        if (p.Editing == id && s.IsDirty)
        {
            if (s.Head != FeatureOf(t))
            {
                Fail($"The folder holds /{s.Head}, not this task's /{FeatureOf(t)}, so its edits can't be recorded here.");
                return;
            }
            try
            {
                var files = s.DirtyFiles().Count;
                var (result, cg) = s.Record(NotesOf(t, start: true)!, t.Reply);
                if (cg is not null && t.Cg != cg) (t.Cg, t.CgTitle) = (cg, Solution.TitleOf(t.Title));
                if (result.Changes.Count > 0)
                {
                    rec = new Recording { Group = result.Changes[0].Group, Time = Now, Reply = t.Reply };
                    t.Recordings.Add(rec);
                    Say(t, "note", $"Recorded {Plural(result.Changes.Count, "change")} to {Plural(files, "file")} in /{FeatureOf(t)}."
                                   + (result.Linked.Count > 0 ? $" It uses other features' work: {string.Join("; ", result.Linked)}." : "")
                                   + (result.Clashes.Count > 0 ? $" Check these, they no longer fit together: {string.Join("; ", result.Clashes)}." : "")
                                   + (result.Drift.Count > 0 ? " " + string.Join(" ", result.Drift) : "")
                                   + (p.Remote is not null ? " Push the task to send it to GitHub." : ""));
                }
            }
            catch (CgException ex)
            {
                Say(t, "error", "Not recorded: " + ex.Message);
                Fail(ex.Message);
                return;
            }
        }
        if (p.Editing == id) p.Editing = null;
        t.Done = true;
        U.Version = U.Compare = null;
        Commit();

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
        // A part of a plan that waited for this goes on with the next part.
        if (t.PartOf is { } whole && !_building.Contains(whole) && Task(whole) is { } w && CanContinuePlan(w)) await ContinuePlan(whole);
    }

    /// <summary>The schema of the agent's answer when it describes a recording's files.</summary>
    public const string AboutSchema = """
        {"type":"object","properties":{"files":{"type":"array","items":{"type":"object",
        "properties":{"path":{"type":"string"},"about":{"type":["string","null"]}},"required":["path","about"]}}},"required":["files"]}
        """;

    /// <summary>
    /// After a recording, asks the agent (reading only, in a copy of the task's session, so it knows what it did) what
    /// each file the recording created or changed is for. A file that had a description keeps it unless its purpose or
    /// behaviour changed. The answers are kept with the recording, as "About this file" from that version on.
    /// </summary>
    private async Task DescribeRecording(WorkTask t, Project p, Solution s, Recording rec)
    {
        List<(string Path, string Act, string? Was)> files;
        try
        {
            var changes = s.Group(rec.Group);
            var before = s.SetAt(changes[0], including: false);
            var said = SaidHere();
            files = s.ActsOf(changes).Where(a => a.Value != "D").OrderBy(a => a.Key, StringComparer.Ordinal)
                .Select(a => (a.Key, a.Value, AboutIn(s, before, a.Key, said))).ToList();
        }
        catch (Exception e) when (e is CgException or IOException) { return; }
        if (files.Count == 0) return;

        var prompt = new StringBuilder()
            .AppendLine("The task's changes were just recorded. For each file below, write \"About this file\": what the file is for and how it does it, in one to three short sentences of Markdown, no heading.")
            .AppendLine("For a file that already has a description, return null unless the file's purpose or behaviour changed; then return the new description.")
            .AppendLine();
        foreach (var (path, act, was) in files)
            prompt.AppendLine($"- `{path}` ({(act == "A" ? "created" : "changed")}): " + (was is null ? "no description yet" : "current description: " + OneLine(was, 600)));
        prompt.AppendLine().Append("""Reply with JSON only: {"files":[{"path":"...","about":"... or null"}]}""");

        var agent = AgentOf(t);
        var key = AboutKey(rec.Group);
        var cancel = new CancellationTokenSource();
        _running[key] = cancel;
        Commit();
        AgentResult result;
        try
        {
            result = await Ask(agent, p, new AgentRequest(p.Folder, prompt.ToString(), t.Session, [], AgentMode.ReadOnly,
                Fork: t.Session is not null, Schema: AboutSchema), _ => { }, cancel.Token);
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
        Commit();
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
        top.AppendLine($"You are working on the task “{t.Title}” in the feature /{feature} of this solution. The folder holds that feature's own files, on the solution's original code.");
        if (t.Parent is not null && Task(t.Parent) is { } parent) top.AppendLine($"It is a sub-task of “{parent.Title}”.");
        if (t.PartOf is not null && Task(t.PartOf) is { } whole)
        {
            var asked = whole.Messages.FirstOrDefault(m => m.Who == "you")?.Text ?? whole.Title;
            top.AppendLine($"It is one part of the task “{whole.Title}” (in /{FeatureOf(whole)}), whose work was split between the features it belongs in. " +
                           "Build only this part, so the other parts can use it.")
               .AppendLine($"The whole task: {OneLine(asked, 600)}");
            var others = (whole.Parts ?? []).Where(x => x.Task != t.Id && x.Work.Length > 0).ToList();
            if (others.Count > 0) top.AppendLine("The other parts: " + string.Join(" ", others.Select(x => $"/{x.Feature}: {OneLine(x.Work, 200)}")));
        }
        var used = t.Uses.Select(u => (Feature: u, Built: project.Where(x => FeatureOf(x) == u).Select(Finished).ToList())).ToList();
        var purposes = Chain(t.Node).Select(n => (n.Feature, Purpose: PurposeOf(n))).Where(x => x.Purpose is not null).ToList();
        var segments = feature.Split('/');
        var chain = Enumerable.Range(1, segments.Length).Select(n => string.Join('/', segments[..n])).ToHashSet();
        var done = project.Where(x => x.Id != t.Id && chain.Contains(FeatureOf(x))).OrderBy(x => x.Recordings[^1].Time).Select(Finished).ToList();
        var said = SaidHere();

        return () =>
        {
            var sb = new StringBuilder().Append(top);
            if (used.Count > 0)
            {
                sb.AppendLine().AppendLine("This feature uses the features below: build on their work rather than writing your own.");
                foreach (var (name, built) in used)
                {
                    var files = s is null ? [] : Safely(() => s.ActsOf(built.SelectMany(x => x.Groups).SelectMany(s.Group)).Keys.ToList(), []);
                    sb.AppendLine($"- /{name}" + (built.Count > 0 ? ": " + string.Join(" ", built.Select(x => $"“{x.Title}”. {OneLine(x.Reply, 300)}")) : "")
                                  + (files.Count > 0 ? " Files: " + string.Join(", ", files) + "." : ""));
                }
            }
            if (copy is not null && s is not null)
                sb.AppendLine().AppendLine($"The code of the features this one uses ({string.Join(", ", Safely(() => AllUses(s, feature), []).Select(f => "/" + f))}) is not in the folder you work in. " +
                                           $"A copy of the solution with all of it is in {copy}: read it there for the names, paths and types to use, as they are there. " +
                                           "Don't change anything in that copy, and don't copy its files or stand-ins for them into this folder: they are put together when the solution is released. " +
                                           "So this folder may not build on its own, and that is expected.");
            if (purposes.Count > 0)
            {
                sb.AppendLine().AppendLine("What the feature and the features it builds on are for:");
                foreach (var (f, purpose) in purposes) sb.AppendLine($"- /{f}: {OneLine(purpose!, 600)}");
            }
            if (s is not null)
            {
                if (done.Count > 0)
                {
                    sb.AppendLine().AppendLine("Work already recorded in this feature and the features it builds on, oldest first:");
                    foreach (var x in done)
                    {
                        var acts = Safely(() => s.ActsOf(x.Groups.SelectMany(s.Group)), []);
                        var files = string.Join(", ", acts.Select(a => $"{a.Key} ({(a.Value == "A" ? "created" : a.Value == "D" ? "deleted" : "changed")})"));
                        sb.AppendLine($"- /{x.Feature}: “{x.Title}”. {OneLine(x.Reply, 300)}" + (files.Length > 0 ? $" Files: {files}." : ""));
                    }
                }
                var about = Safely(() =>
                {
                    // Only the files something was said about: a large project has thousands of others.
                    var described = s.DescribedFiles().Concat(said.Values.SelectMany(x => x.About.Keys)).ToHashSet(StringComparer.Ordinal);
                    if (described.Count == 0) return [];
                    var set = s.SetOf(feature);
                    return s.FilesOf(feature).Where(described.Contains).Select(path => (path, AboutIn(s, set, path, said))).Where(x => x.Item2 is not null).ToList();
                }, []);
                if (about.Count > 0)
                {
                    sb.AppendLine().AppendLine("What the feature's files are for:");
                    foreach (var (path, text) in about) sb.AppendLine($"- {path}: {OneLine(text!, 300)}");
                }
                if (done.Count > 0 || about.Count > 0)
                    sb.AppendLine().AppendLine("Start from this instead of exploring the solution again; open a file only when you need its details.");
            }
            sb.AppendLine().AppendLine(LayoutRule);
            sb.AppendLine().Append("Keep replies short: a sentence or two on what you changed, or one short question if you need an answer. " +
                                   "Don't narrate what you are about to do or what you read, and don't repeat the request.");
            var brief = sb.ToString();
            return brief.Length <= 16_000 ? brief : brief[..16_000];
        };

        (string Feature, string Title, string Reply, List<string> Groups) Finished(WorkTask x)
            => (FeatureOf(x), x.Title, x.Recordings[^1].Reply ?? "", x.Recordings.Select(r => r.Group).ToList());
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
