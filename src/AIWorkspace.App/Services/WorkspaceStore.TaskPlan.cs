using System.Text;
using System.Text.Json;
using AIWorkspace.App.Model;
using ChangeGraph.Engine;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>
/// A new task's plan: before anything is made, the agent (reading only) decides which features its work belongs in,
/// reusing features that fit (an empty one especially) and proposing new ones where none does. When it all fits the
/// task's own feature the task just starts. When it spreads, the plan waits for approval; then each part in another
/// feature becomes its own task there, built and recorded in order, and the features that use one are linked to it: the
/// agent gets its code to read, and it goes along when they are published or released. The task itself comes last and
/// stays open, like any task.
/// </summary>
public sealed partial class WorkspaceStore
{
    /// <summary>The schema of the agent's plan for a new task.</summary>
    public const string TaskPlanSchema = """
        {"type":"object","properties":{"parts":{"type":"array","items":{"type":"object","properties":{
        "feature":{"type":"string"},"new":{"type":"boolean"},"purpose":{"type":"string"},"work":{"type":"string"},
        "files":{"type":"array","items":{"type":"string"}},"uses":{"type":"array","items":{"type":"string"}}},"required":["feature","work"]}}},"required":["parts"]}
        """;

    /// <summary>The tasks the agent is planning (it reads; nothing is made).</summary>
    private readonly HashSet<string> _planning = new(StringComparer.Ordinal);

    public bool IsPlanning(string taskId) => _planning.Contains(taskId);

    /// <summary>The one line of the brief and the plan that keeps files out of folders named after features.</summary>
    private const string LayoutRule =
        "Feature names are not folder names: put files where the solution's own layout and conventions say (for example a components folder), " +
        "never in folders named after features.";

    /// <summary>Plans a new task, then starts it in its feature, or leaves the plan for approval when it spreads.</summary>
    private async Task<bool> PlanThenRun(WorkTask task, Project p, Solution s, string text, CancellationTokenSource cancel)
    {
        _planning.Add(task.Id);
        Commit();
        var agent = AgentOf(task);
        void Ends()
        {
            _planning.Remove(task.Id);
            _running.Remove(task.Id);
            EndTurn(task);
            cancel.Dispose();
        }
        try
        {
            if (await Turn(task, cancel.Token)) await Prepare(task, p, s, cancel.Token);
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            Ends();
            Say(task, "error", ex.Message);
            JobEnds(task, JobEnd.Problem);
            Commit();
            return false;
        }
        AgentResult result;
        try
        {
            var request = new AgentRequest(WorkFolder(task), TaskPlanPrompt(task, p, s, text), null, [], AgentMode.ReadOnly, Schema: TaskPlanSchema);
            result = cancel.IsCancellationRequested ? new AgentResult(null, null, "Stopped.") : await Ask(agent, p, request, _ => { }, cancel.Token, FeatureOf(task));
        }
        catch (Exception ex)
        {
            result = new AgentResult(null, null, ex.Message);
        }
        _planning.Remove(task.Id);
        if (cancel.IsCancellationRequested)
        {
            Ends();
            Say(task, "note", "Stopped while planning: nothing was made. Send a prompt to work on it here.");
            JobEnds(task, null);
            Commit();
            return false;
        }
        var feature = FeatureOf(task);
        var parts = result.Error is null ? Safely(() => ParseTaskPlan(result.Reply, feature, s.WorkFeatures().Select(f => f.Name).ToHashSet(StringComparer.Ordinal), s.Trunk), null) : null;
        if (parts is null)
            Say(task, "note", $"{agent.Name} couldn't plan where this work goes ({result.Error ?? "its answer had no plan"}), so it works on it all in /{feature}.");
        else if (Spreads(parts))
        {
            Ends();
            task.Plan = parts;
            task.Queued = text;
            Say(task, "note", $"This work spreads beyond /{feature}. Review where {agent.Name} suggests each part goes: nothing is made until you go ahead.");
            JobEnds(task, JobEnd.Plan);
            Commit();
            return false;
        }
        return await Run(task, p, s, text, cancel);
    }

    /// <summary>Whether a plan does more than work in the task's own feature: other parts, new features, or features to use.</summary>
    public static bool Spreads(List<PlanPart> parts) => parts.Count > 1 || parts.Any(x => x.New || x.Uses.Count > 0);

    private string TaskPlanPrompt(WorkTask task, Project p, Solution s, string text)
    {
        var feature = FeatureOf(task);
        var sb = new StringBuilder()
            .AppendLine("Plan where the work of a new task belongs in this solution, before anyone changes a file. Read only: change nothing.")
            .AppendLine().AppendLine($"The task, started in the feature /{feature}:").AppendLine(text).AppendLine()
            .AppendLine("The solution's features, with what each is for and the files it has made itself. A sub-feature builds on its parent and holds its parent's files; " +
                        "features side by side don't see each other's files unless one uses the other:");
        foreach (var f in s.WorkFeatures().OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            var own = Safely(() => f.Changes.Select(s.ChangeById).OfType<ChangeGraph.Model.Change>()
                .SelectMany(s.PathsOf).Distinct().Take(8).ToList(), []);
            var purpose = p.Purposes.GetValueOrDefault(f.Name) is { Length: > 0 } why ? OneLine(why, 200) : "no purpose given";
            var code = p.Files.GetValueOrDefault(f.Name, []);
            sb.AppendLine($"- /{f.Name}: {purpose}. " + (own.Count > 0 ? "Files: " + string.Join(", ", own) + "." : code.Count > 0 ? "No files of its own yet." : "No files yet.")
                          + (code.Count > 0 ? $" Of the original code: {string.Join(", ", code.Take(8))}{(code.Count > 8 ? ", …" : "")}." : ""));
        }
        sb.AppendLine()
            .AppendLine("Decide which features the work belongs in:")
            .AppendLine("- Put each part in the feature whose purpose fits it best. Reuse an existing feature that fits, an empty one especially, rather than building its work into /" + feature + ".")
            .AppendLine("- Something other features could use too (a button, a call to action, a form field) belongs in its own feature, not inside the first one that needs it.")
            .AppendLine("- Before proposing a new feature, check every feature above by name and by purpose. If one already covers the part, even in other words " +
                        "(a call to action and a CTA button are the same thing; an image and a picture are), use that one. " +
                        "Features are made to be reused: a new one that duplicates an existing one splits the work in two.")
            .AppendLine("- Only when no feature covers a part, propose a new one (\"new\": true): a sub-feature where it belongs, or a new top-level feature. " +
                        "Names use letters, digits, - _ or . (no spaces); give it a one-sentence purpose.")
            .AppendLine("- For the new ones together: " + TreeRules)
            .AppendLine("- When what a part is about is in the solution's code already and nothing in it has to change, leave its \"work\" empty: the feature is made, and nobody is sent to build what is there. " +
                        "A task that only asks to find or list features is such a one: all its parts have empty \"work\", but the last.")
            .AppendLine("- \"files\": for a new feature, the files and folders (with a / at the end) of the code there already that mainly belong to it, if any.")
            .AppendLine($"- The part for /{feature} is this task itself: put it last. The other parts come first, each before the parts that use it.")
            .AppendLine("- \"uses\" lists the features a part builds on (existing ones, or new ones in the plan), other than its own parent features. " +
                        "Whatever a part uses goes along with it when it is published or released.")
            .AppendLine($"- If all the work fits /{feature}, reply with that one part and nothing in \"uses\".")
            .AppendLine("- \"work\" says what to build in that feature, in a few sentences, for someone who hasn't seen the task.")
            .AppendLine("- " + LayoutRule)
            .Append("""Reply with JSON only, features as full paths: {"parts":[{"feature":"/Components/CallToAction","new":false,"purpose":"","work":"...","uses":[]},""")
            .Append($$"""{"feature":"/{{feature}}","new":false,"purpose":"","work":"...","uses":["/Components/CallToAction"]}]}""");
        return sb.ToString();
    }

    /// <summary>
    /// The agent's plan, checked: features as full paths (main, which holds no work, taken off the front; work for main
    /// itself is the task's own), names ChangeGraph takes, a new feature's missing parents added, uses only of features in
    /// the solution or the plan and not the part's own parents; parts in build order (a part before those that use it),
    /// the task's own feature last. Null without JSON.
    /// </summary>
    public static List<PlanPart>? ParseTaskPlan(string? reply, string feature, IReadOnlySet<string> features, string trunk = "main")
    {
        if (reply is null) return null;
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        JsonElement items;
        try
        {
            using var doc = JsonDocument.Parse(reply[a..(b + 1)]);
            if (!doc.RootElement.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array) return null;
            items = parts.Clone();
        }
        catch (JsonException) { return null; }

        string? Path(string? raw)
        {
            var path = (raw ?? "").Trim().Trim('/');
            if (path.Length == 0) return null;
            if (features.Contains(path)) return path;
            if (path == trunk) return feature;
            if (path.StartsWith(trunk + "/", StringComparison.Ordinal)) path = path[(trunk.Length + 1)..];
            if (path == Repository.LatestBranch) return null;   // ChangeGraph's own branch
            var segments = path.Split('/');
            return segments.Any(x => x.Length == 0 || FeatureNameProblem(x) is not null) ? null : path;
        }
        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";

        var list = new List<PlanPart>();
        foreach (var e in items.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || Path(Str(e, "feature")) is not { } path) continue;
            var uses = e.TryGetProperty("uses", out var u) && u.ValueKind == JsonValueKind.Array
                ? u.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Path(x.GetString())).OfType<string>().ToList() : [];
            var work = Str(e, "work");
            var files = e.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array
                ? fs.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => FileOwners.Clean(x.GetString())).OfType<string>().Distinct().ToList() : [];
            if (list.FirstOrDefault(x => x.Feature == path) is { } same)
            {
                same.Work = (same.Work + "\n" + work).Trim();
                same.Uses = same.Uses.Union(uses).ToList();
                same.Files = same.Files.Union(files).ToList();
                continue;
            }
            list.Add(new PlanPart { Feature = path, New = !features.Contains(path), Purpose = Str(e, "purpose"), Work = work, Uses = uses, Files = files });
        }
        // A "new" feature with the name of one that's there (anywhere in the tree) is that one: reuse it, not a second copy.
        static string Key(string path) => new string(path[(path.LastIndexOf('/') + 1)..].Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        foreach (var x in list.Where(x => x.New).ToList())
        {
            var same = features.Where(f => Key(f) == Key(x.Feature)).ToList();
            if (same.Count != 1) continue;
            var was = x.Feature;
            if (list.FirstOrDefault(y => y.Feature == same[0]) is { } there)
            {
                there.Work = (there.Work + "\n" + x.Work).Trim();
                there.Uses = there.Uses.Union(x.Uses).ToList();
                list.Remove(x);
            }
            else
            {
                x.Feature = same[0];
                x.New = false;
                x.Purpose = "";
            }
            foreach (var y in list) y.Uses = y.Uses.Select(u => u == was ? same[0] : u).ToList();
        }
        // A new feature's parents are there, or made too (before it).
        foreach (var x in list.Where(x => x.New).ToList())
        {
            var segments = x.Feature.Split('/');
            for (var n = segments.Length - 1; n >= 1; n--)
            {
                var parent = string.Join('/', segments[..n]);
                if (features.Contains(parent) || list.Any(y => y.Feature == parent)) continue;
                list.Insert(list.IndexOf(x), new PlanPart { Feature = parent, New = true });
            }
        }
        // The task's own feature is a part, and it isn't new.
        if (list.FirstOrDefault(x => x.Feature == feature) is not { } own)
            list.Add(own = new PlanPart { Feature = feature });
        own.New = false;
        // Uses: of features that are there or planned, not of the part itself or its parents (it holds their files already).
        var known = features.Union(list.Select(x => x.Feature)).ToHashSet(StringComparer.Ordinal);
        foreach (var x in list)
            x.Uses = x.Uses.Distinct().Where(f => known.Contains(f) && Usable(x.Feature, f)).ToList();
        // A planned part with nothing to do makes nothing: drop it, unless it's a new feature (or another part's parent).
        list.RemoveAll(x => x != own && !x.New && x.Work.Length == 0);

        // Build order: each part after the parts it uses (and after its parent, when that is planned); the task's own last.
        var ordered = new List<PlanPart>();
        var placing = new HashSet<PlanPart>();
        void Place(PlanPart x)
        {
            if (ordered.Contains(x) || !placing.Add(x)) return;   // placed, or in a cycle: leave it where it is
            var parent = x.Feature.Contains('/') ? x.Feature[..x.Feature.LastIndexOf('/')] : null;
            foreach (var y in list.Where(y => y != own && (x.Uses.Contains(y.Feature) || y.Feature == parent))) Place(y);
            ordered.Add(x);
        }
        foreach (var x in list.Where(x => x != own)) Place(x);
        ordered.Add(own);
        return ordered;
    }

    /// <summary>
    /// Goes ahead with a task's plan: makes its new features, a task in each other feature for its part, and builds them
    /// in order (<see cref="ContinuePlan"/>).
    /// </summary>
    public async Task ApproveTaskPlan(string id)
    {
        if (Task(id) is not { Plan: { } plan } t || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s) return;
        if (Shaping(p.Id) is { } use) { Fail(use); return; }
        var made = plan.Where(x => x.New).ToList();
        if (made.Count > 0)
        {
            try
            {
                foreach (var x in made.Where(x => !s.HasFeature(x.Feature))) s.NewFeature(x.Feature);
            }
            catch (CgException ex) { _nodes = null; Fail(ex.Message); return; }
            foreach (var x in made.Where(x => x.Purpose.Length > 0)) p.Purposes[x.Feature] = x.Purpose;
            // Files another feature has already stay with that one.
            var taken = p.Files.Where(x => x.Key != s.Trunk).SelectMany(x => x.Value).Select(x => x.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
            foreach (var x in made)
                if (x.Files.Where(f => taken.Add(f.TrimEnd('/'))).ToList() is { Count: > 0 } files) p.Files[x.Feature] = files;
            Tidy(p);
            if (made.Exists(x => x.Files.Count > 0)) LinksRead = ReadLinks(p, s);
            _nodes = null;
        }
        foreach (var x in plan)
        {
            if (x.Feature == FeatureOf(t)) { x.Task = t.Id; t.Uses = x.Uses; continue; }
            if (x.Work.Length == 0) continue;   // a new feature made only as a parent, or whose code is there already
            var part = new WorkTask
            {
                Id = NewId("t-"), Node = NodeId(p.Id, x.Feature), Title = TitleOf(x.Work), Time = Now,
                PartOf = t.Id, Queued = x.Work, Uses = x.Uses,
            };
            Say(part, "note", $"Part of “{t.Title}”, planned from /{FeatureOf(t)}.");
            D.Tasks.Add(part);
            x.Task = part.Id;
        }
        t.Parts = plan;
        t.Plan = null;
        var steps = plan.Where(x => x.Task is not null && x.Task != t.Id).ToList();
        Say(t, "note", (made.Count > 0 ? $"Made {Plural(made.Count, "feature")}: {string.Join(", ", made.Select(x => "/" + x.Feature))}. " : "")
                       + (steps.Count > 0
                           ? $"Building {Plural(steps.Count, "part")} first, each as its own task in its feature and recorded there when {AgentOf(t).Name} finishes it: "
                             + string.Join("; ", steps.Select(x => $"/{x.Feature}")) + ". Then this task, building on them."
                           : "Working on it here" + (t.Uses.Count > 0 ? ", building on " + string.Join(", ", t.Uses.Select(f => "/" + f)) : "") + "."));
        Commit();
        await ContinuePlan(t.Id);
    }

    /// <summary>Drops a task's plan: works on it all in its own feature instead.</summary>
    public async Task AllHere(string id)
    {
        if (Task(id) is not { Plan: not null } t) return;
        t.Plan = null;
        Say(t, "note", $"Working on it all in /{FeatureOf(t)}, as planned by you.");
        Commit();
        if (Proj(ProjectOf(t)) is { } p && Sol(p.Id) is { } s) await RunQueued(t, p, s);
    }

    /// <summary>Drops a task whose plan wasn't approved: nothing was made.</summary>
    public void CancelTaskPlan(string id)
    {
        if (Task(id) is not { Plan: not null } t) return;
        RemoveTasks([t.Id]);
        SelectTask(null);
        Commit();
    }

    /// <summary>
    /// Puts a part of a plan under review in another feature: one that's there, or the new one it proposed. Into a feature
    /// another part is in, the two become one part. The parts that used it use the new place.
    /// </summary>
    public void MovePart(string taskId, string from, string to)
    {
        if (Task(taskId) is not { Plan: { } plan } t || from == to || from == FeatureOf(t) || Sol(ProjectOf(t)) is not { } s) return;
        if (plan.FirstOrDefault(x => x.Feature == from) is not { } part) return;
        if (plan.FirstOrDefault(x => x.Feature == to) is { } same)
        {
            same.Work = (same.Work + "\n" + part.Work).Trim();
            same.Uses = same.Uses.Union(part.Uses).ToList();
            plan.Remove(part);
        }
        else
        {
            if (!s.HasFeature(to) || s.IsTrunk(to)) return;
            part.Feature = to;
            part.New = false;
            part.Purpose = "";
        }
        foreach (var x in plan)
            x.Uses = x.Uses.Select(u => u == from ? to : u).Distinct().Where(u => Usable(x.Feature, u)).ToList();
        // A new feature that only held the moved one goes too.
        plan.RemoveAll(x => x.New && x.Work.Length == 0 && !plan.Any(y => y.Feature.StartsWith(x.Feature + "/", StringComparison.Ordinal)));
        Commit();
    }

    /// <summary>The part the plan is marking as done itself (its done box is shut to everyone else while the plan builds).</summary>
    private readonly HashSet<string> _recordingPart = new(StringComparer.Ordinal);

    /// <summary>The tasks whose plan is building its parts now (running, recording, describing).</summary>
    private readonly HashSet<string> _building = new(StringComparer.Ordinal);

    /// <summary>Whether this task's plan, or the plan it is a part of, is building now.</summary>
    public bool IsBuilding(WorkTask t) => _building.Contains(t.Id) || t.PartOf is { } whole && _building.Contains(whole);

    /// <summary>The plan's next part to build: the first not done, or null when only the task itself is left.</summary>
    private WorkTask? NextPart(WorkTask t)
        => (t.Parts ?? []).Select(x => Task(x.Task)).OfType<WorkTask>().FirstOrDefault(x => !x.Done) is { } next && next != t ? next : null;

    /// <summary>Whether a task's approved plan can go on: its next part is waiting for its turn, and nothing is running or building.</summary>
    public bool CanContinuePlan(WorkTask t)
        => !_building.Contains(t.Id) && Shaping(ProjectOf(t)) is null && !IsBusy(t) && (NextPart(t) is not { } part || !IsBusy(part)) && (NextPart(t) is { Queued: not null } || t.Parts is not null && NextPart(t) is null && t.Queued is not null);

    /// <summary>
    /// Where a task's plan is, for its chat: the part being built, the next one, or the part that has to be marked as
    /// done before the rest goes on (with that task, to open it). Null when there's no plan, or only the task itself is left.
    /// </summary>
    public (string Text, WorkTask? Waiting)? PlanStatus(WorkTask t)
    {
        if (t.Parts is not { } parts) return null;
        var tasks = parts.Select(x => Task(x.Task)).OfType<WorkTask>().ToList();
        var next = NextPart(t);
        if (_building.Contains(t.Id))
        {
            if (next is null) return null;
            var n = tasks.IndexOf(next) + 1;
            return (Running.Contains(next.Id)
                ? $"Building part {n} of {tasks.Count}: “{next.Title}” in /{FeatureOf(next)}…"
                : $"Recording part {n} of {tasks.Count}, “{next.Title}”, in /{FeatureOf(next)}…", null);
        }
        if (next is null) return t.Queued is not null ? ("The parts are built: this task is next.", null) : null;
        if (IsHanding(next)) return ($"“{next.Title}” in /{FeatureOf(next)} waits for a change in another feature. The plan goes on when it is done.", next);
        if (IsBusy(next)) return ($"“{next.Title}” in /{FeatureOf(next)} is being worked on. The plan goes on when it is done.", next);
        if (next.Queued is not null) return ($"Next: “{next.Title}” in /{FeatureOf(next)}.", null);
        return ($"Waiting for “{next.Title}” in /{FeatureOf(next)}: it isn't marked as done (it was stopped, had a problem, or was reopened). " +
                "Check it and mark it as done to record it; the plan then goes on by itself.", next);
    }

    /// <summary>
    /// Builds the plan's parts in order: each part's task in its feature, recorded (marked as done) when the agent
    /// finishes it, so the next can build on it. Stops at a part that failed, was stopped, or is open for more prompts;
    /// Continue picks it up from there. The task itself comes last and stays open.
    /// </summary>
    public async Task ContinuePlan(string id)
    {
        if (Task(id) is not { Parts: { } parts } t || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s) return;
        if (!_building.Add(t.Id)) return;   // already going
        JobStarts(t);
        try
        {
            foreach (var x in parts)
            {
                if (Task(x.Task) is not { } part || part.Done) continue;
                // A part not done and not waiting for its turn holds the plan up (PlanStatus says so); the task itself
                // takes prompts from here as any task does.
                if (part.Queued is null) return;
                if (part == t) _building.Remove(t.Id);   // the task's own turn: it isn't a part being built
                if (!await RunQueued(part, p, s) || part == t) return;
                // It waits for another feature: it is recorded when it has gone on and finished, and the plan with it.
                if (IsHanding(part)) { part.Auto = true; return; }
                if (part.Done) continue;
                _recordingPart.Add(part.Id);
                try { await ToggleDone(part.Id); }
                finally { _recordingPart.Remove(part.Id); }
                if (!part.Done) return;
            }
        }
        finally
        {
            _building.Remove(t.Id);
            // The task's own turn has told how it ended; before that, the plan stopped at a part.
            if (!IsHanding(t) && !IsBusy(t) && _jobs.Exists(j => j.Task == t.Id && j.End is null)) JobEnds(t, PlanStatus(t) is null ? null : JobEnd.Waiting);
            Commit();
            NextAsked(p.Id);
        }
    }

    /// <summary>
    /// Whether work in <paramref name="feature"/> can use <paramref name="used"/>: not itself, and not one of its parents
    /// (it has their files already). A feature under it is fine: nothing is copied into either.
    /// </summary>
    public static bool Usable(string feature, string used)
        => used != feature && !feature.StartsWith(used + "/", StringComparison.Ordinal);

    /// <summary>
    /// Sends a task's queued prompt: the feature is linked to those it uses, and the agent works in the task's folder.
    /// Returns whether it finished without a problem.
    /// </summary>
    private async Task<bool> RunQueued(WorkTask t, Project p, Solution s)
    {
        if (t.Queued is not { } text) return false;
        if (Shaping(p.Id) is { } shaping) { Fail(shaping); return false; }
        if (InPlace(t))
        {
            if (InUse(p.Id) is { } use) { Fail(use); return false; }
            if (!FolderIsFree(t, p, s)) return false;
            p.Editing = t.Id;
        }
        else if (BusyInChain(t)) return false;
        var feature = FeatureOf(t);
        List<string> linked;
        try
        {
            linked = s.Link(feature, t.Uses.Where(u => s.HasFeature(u) && Usable(feature, u)));
        }
        catch (CgException ex)
        {
            Say(t, "error", ex.Message);
            Fail(ex.Message);
            Commit();
            return false;
        }
        if (linked.Count > 0) Say(t, "note", $"/{feature} uses {string.Join(", ", linked.Select(f => "/" + f))} from now on: their work stays in their own features, and goes along when /{feature} is published or released.");
        t.Queued = null;
        return await Begin(t, p, s, text, silent: t.AskedBy is not null || t.PartOf is null && t.Messages.Any(m => m.Who == "you"));
    }

    /// <summary>A task's title from what it is to do: its first line, cut short.</summary>
    private static string TitleOf(string text)
    {
        var title = text.Split('\n')[0].Trim();
        return title.Length > 80 ? title[..77].TrimEnd() + "…" : title;
    }
}
