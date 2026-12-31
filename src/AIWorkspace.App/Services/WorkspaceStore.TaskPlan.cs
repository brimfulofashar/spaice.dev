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
/// feature becomes its own task there, built and recorded once those it needs are (so those that don't need each other are
/// built at the same time), and the features that use one are linked to it: the agent gets its code to read, and it goes
/// along when they are published or released. The task itself comes last and stays open, like any task.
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
        if (parts is not null) parts = Safely(() => WithUsesNow(parts, feature, f => s.HasFeature(f) ? AllUses(s, f) : []), parts);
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
            .AppendLine("- Parts that don't use each other are built at the same time, by agents who don't see each other's work. So when a part needs something another one makes, say so in \"uses\"; " +
                        "and don't say so when it doesn't, since it would wait for nothing.")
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

        return InOrder(list, own);
    }

    /// <summary>
    /// The plan in build order, counting what the features use already: a part comes after the parts in features its own
    /// uses, whether the agent said so or not. Where the plan has it the other way round, the plan goes.
    /// </summary>
    public static List<PlanPart> WithUsesNow(List<PlanPart> plan, string feature, Func<string, IReadOnlyCollection<string>> usesNow)
    {
        var own = plan.Find(x => x.Feature == feature)!;
        foreach (var x in plan) x.After = [];
        plan = InOrder(plan, own);
        foreach (var x in plan.Where(x => x != own && !x.New).ToList())
        {
            var uses = usesNow(x.Feature);
            foreach (var y in plan.Where(y => y != own && !BuildsOn(x, y) && uses.Contains(y.Feature)).ToList())
            {
                if (y == x || Needs(plan, y).Contains(x)) continue;
                x.After.Add(y.Feature);
                plan = InOrder(plan, own);
            }
        }
        return plan;
    }

    /// <summary>Whether a part builds on another: it uses it, its feature does already, or it is in a feature under it.</summary>
    private static bool BuildsOn(PlanPart x, PlanPart y) => x != y && (x.Uses.Contains(y.Feature) || x.After.Contains(y.Feature) || x.Feature.StartsWith(y.Feature + "/", StringComparison.Ordinal));

    /// <summary>A plan's parts in build order: each after the parts it builds on, the task's own last.</summary>
    private static List<PlanPart> InOrder(List<PlanPart> parts, PlanPart own)
    {
        var ordered = new List<PlanPart>();
        var placing = new HashSet<PlanPart>();
        void Place(PlanPart x)
        {
            if (ordered.Contains(x) || !placing.Add(x)) return;   // placed, or in a cycle: leave it where it is
            foreach (var y in parts.Where(y => y != own && BuildsOn(x, y))) Place(y);
            ordered.Add(x);
        }
        foreach (var x in parts.Where(x => x != own)) Place(x);
        ordered.Add(own);
        return ordered;
    }

    /// <summary>
    /// The parts that have to be done before one can begin: those it builds on, and what those build on. Only parts before
    /// it in the plan's order count, so that two that use each other don't wait for each other for ever.
    /// </summary>
    private static List<PlanPart> Needs(List<PlanPart> plan, PlanPart part)
    {
        var found = new List<PlanPart>();
        void Add(PlanPart x)
        {
            foreach (var y in plan.TakeWhile(y => y != x).Where(y => BuildsOn(x, y) && !found.Contains(y)).ToList())
            {
                found.Add(y);
                Add(y);
            }
        }
        Add(part);
        return found;
    }

    /// <summary>
    /// The parts of a task's plan, with their number (0 for a new feature nothing is built in) and when each begins, in
    /// words; null where that goes without saying, since there is only one part before the task itself.
    /// </summary>
    public static List<(PlanPart Part, int Number, string? Begins)> Steps(List<PlanPart> plan, string own)
    {
        var steps = plan.Where(x => x.Work.Length > 0 || x.Feature == own).ToList();
        int Number(PlanPart x) => steps.IndexOf(x) + 1;
        string? Begins(PlanPart x)
        {
            if (steps.Count < 3 || Number(x) == 0) return null;
            if (x.Feature == own) return "Begins when the others are done";
            var needs = Needs(plan, x).Where(steps.Contains).ToList();
            // Not those that go without saying, since another one needs them.
            var last = needs.Where(y => !needs.Exists(z => z != y && Needs(plan, z).Contains(y))).Select(Number).Order().Select(n => n.ToString()).ToList();
            return last.Count == 0 ? "Begins right away" : $"Begins when {Listed(last)} {(last.Count == 1 ? "is" : "are")} done";
        }
        return plan.Select(x => (x, Number(x), Begins(x))).ToList();
    }

    /// <summary>What a run that the user stopped says.</summary>
    private const string StoppedText = "Stopped.";

    /// <summary>"a", "a and b", "a, b and c".</summary>
    private static string Listed(IReadOnlyList<string> all) => all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all.SkipLast(1))} and {all[^1]}";

    /// <summary>
    /// Goes ahead with a task's plan: makes its new features, a task in each other feature for its part, and builds them
    /// (<see cref="ContinuePlan"/>).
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
                             + string.Join("; ", steps.Select(x => $"/{x.Feature}")) + "." + (ReadyParts(t).Count > 1 ? " Those that don't need each other are built at the same time." : "") + " Then this task, building on them."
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
        // What the parts use may have changed, and with it which come first.
        t.Plan = Safely(() => WithUsesNow(plan, FeatureOf(t), f => s.HasFeature(f) ? AllUses(s, f) : []), plan);
        Commit();
    }

    /// <summary>The part the plan is marking as done itself (its done box is shut to everyone else while the plan builds).</summary>
    private readonly HashSet<string> _recordingPart = new(StringComparer.Ordinal);

    /// <summary>The tasks whose plan is building its parts now (running, recording, describing).</summary>
    private readonly HashSet<string> _building = new(StringComparer.Ordinal);

    /// <summary>The parts being built now, from when a plan begins them until they are recorded or left off.</summary>
    private readonly HashSet<string> _inHand = new(StringComparer.Ordinal);

    /// <summary>The plans the user stopped: what is being recorded ends, and nothing else begins.</summary>
    private readonly HashSet<string> _halted = new(StringComparer.Ordinal);

    /// <summary>Set for a plan that is building to look again for parts that can begin.</summary>
    private readonly Dictionary<string, TaskCompletionSource> _lookAgain = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether this task's plan is building now, or the plan it is a part of. A part that was left off is out of it, though
    /// others are still being built: it takes prompts and can be marked as done.
    /// </summary>
    public bool IsBuilding(WorkTask t) => _building.Contains(t.Id) || t.PartOf is { } whole && _building.Contains(whole) && !LeftOff(t);

    /// <summary>Whether a part was begun and nobody goes on with it for the plan: it was stopped, had a problem, was reopened, or waits for another feature.</summary>
    private bool LeftOff(WorkTask part) => part is { Done: false, Queued: null } && !_inHand.Contains(part.Id);

    /// <summary>The tasks of a plan's parts, in its order, the task itself last.</summary>
    private List<WorkTask> PartsOf(WorkTask t) => (t.Parts ?? []).Select(x => Task(x.Task)).OfType<WorkTask>().ToList();

    /// <summary>The plan's parts that can begin: nothing was begun for them yet, and all they need is done.</summary>
    private List<WorkTask> ReadyParts(WorkTask t)
        => t.Parts is not { } plan ? []
            : plan.Where(x => Task(x.Task) is { Done: false, Queued: not null } part && part != t && !IsBusy(part) && Needs(plan, x).TrueForAll(y => Task(y.Task) is not { } needed || needed.Done && !_inHand.Contains(needed.Id)))
                .Select(x => Task(x.Task)!).ToList();

    /// <summary>Whether all parts of a task's plan are done, so that only the task itself is left.</summary>
    private bool PartsDone(WorkTask t) => PartsOf(t).TrueForAll(x => x == t || x.Done);

    /// <summary>Whether a task's approved plan can go on: a part can begin, or the task itself can, and the plan isn't building.</summary>
    public bool CanContinuePlan(WorkTask t)
        => t is { Parts: not null, Rejected: false } && !_building.Contains(t.Id) && Shaping(ProjectOf(t)) is null && !IsBusy(t) && (ReadyParts(t).Count > 0 || PartsDone(t) && t.Queued is not null);

    /// <summary>
    /// Where a task's plan is, for its chat: the parts being built, the next ones, and those that have to be marked as done
    /// before the rest goes on (with the first of those tasks, to open it). Null when there's no plan, or only the task itself is left.
    /// </summary>
    public (string Text, WorkTask? Waiting)? PlanStatus(WorkTask t)
    {
        if (t.Parts is null || t.Rejected) return null;
        var tasks = PartsOf(t);
        var open = tasks.Where(x => x != t && !x.Done).ToList();
        var building = _building.Contains(t.Id);
        var lines = new List<string>();
        if (building)
        {
            var going = tasks.Where(x => _inHand.Contains(x.Id)).ToList();
            string Number(WorkTask x) => $"part {tasks.IndexOf(x) + 1}";
            if (going is [var one])
                lines.Add(Running.Contains(one.Id)
                    ? $"Building {Number(one)} of {tasks.Count}: “{one.Title}” in /{FeatureOf(one)}…"
                    : $"Recording {Number(one)} of {tasks.Count}, “{one.Title}”, in /{FeatureOf(one)}…");
            else if (going.Count > 1)
                lines.Add($"Building {going.Count} of {tasks.Count} parts at the same time:"
                    + string.Concat(going.Select(x => $"\n- {Number(x)}, “{x.Title}” in /{FeatureOf(x)}: {(IsWaiting(x.Id) ? "waits for its turn" : Running.Contains(x.Id) ? "being built" : "being recorded")}")));
        }
        else if (open.Count == 0) return t.Queued is not null ? (tasks.Exists(x => x.Rejected) ? "No part is left to build: this task is next." : "The parts are built: this task is next.", null) : null;
        var left = open.Where(LeftOff).ToList();
        var idle = left.Where(x => !IsHanding(x) && !IsBusy(x)).ToList();
        string Named(IEnumerable<WorkTask> some) => Listed(some.Select(x => $"“{x.Title}” in /{FeatureOf(x)}").ToList());
        foreach (var x in left.Except(idle))
            lines.Add($"{Named([x])} {(IsHanding(x) ? "waits for a change in another feature" : "is being worked on")}. The plan goes on when it is done.");
        if (idle.Count == 1)
            lines.Add($"Waiting for {Named(idle)}: it isn't marked as done (it was stopped, had a problem, or was reopened). Check it and mark it as done to record it; the plan then goes on by itself.");
        else if (idle.Count > 1)
            lines.Add($"Waiting for {Named(idle)}: they aren't marked as done (they were stopped, had a problem, or were reopened). Check each and mark it as done to record it; the plan then goes on by itself.");
        if (!building && ReadyParts(t) is { Count: > 0 } next)
            lines.Add($"Next{(next.Count > 1 ? ", at the same time" : "")}: {Named(next)}."
                + string.Concat(next.Where(x => _troubled.Contains(x.Id)).Select(x => x.Messages.FindLast(m => m.Who == "error")).OfType<Message>().Select(m => m.Text).Where(why => why != StoppedText).Distinct().Select(why => "\nIt couldn't begin: " + OneLine(why, 200))));
        return lines.Count == 0 ? null : (string.Join('\n', lines), idle.FirstOrDefault() ?? left.FirstOrDefault());
    }

    /// <summary>
    /// Builds the plan's parts, each in a task in its feature that is recorded (marked as done) when the agent finishes
    /// it. A part begins once all it needs is done, so those that don't need each other are built at the same time, as
    /// far as agents may (see <see cref="Turn"/>). One that failed, was stopped, or is open for more prompts holds up only
    /// those that need it, and the task itself, which comes last and stays open. When nothing more can begin the plan
    /// ends here; Continue, or marking what holds it up as done, picks it up again.
    /// </summary>
    public async Task ContinuePlan(string id)
    {
        if (Task(id) is not { Parts: not null } t || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s) return;
        if (!_building.Add(t.Id)) return;   // already going
        _halted.Remove(t.Id);
        JobStarts(t);
        var (begun, going) = (new HashSet<string>(StringComparer.Ordinal), new List<Task>());
        try
        {
            while (true)
            {
                var again = _lookAgain[t.Id] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                // One that couldn't begin isn't tried over and over.
                if (!_halted.Contains(t.Id))
                    foreach (var part in ReadyParts(t).Where(x => begun.Add(x.Id)).ToList()) going.Add(BuildPart(part, p, s));
                if (going.Count == 0) break;
                Commit();
                await System.Threading.Tasks.Task.WhenAny([.. going, again.Task]);
                foreach (var ended in going.Where(x => x.IsCompleted).ToList())
                {
                    going.Remove(ended);
                    await ended;
                }
            }
            if (_halted.Contains(t.Id) || !PartsDone(t) || t.Queued is null) return;
            // The task's own turn: it isn't a part being built, and takes prompts from here as any task does.
            _building.Remove(t.Id);
            await RunQueued(t, p, s);
        }
        finally
        {
            _building.Remove(t.Id);
            _lookAgain.Remove(t.Id);
            // The task's own turn has told how it ended; before that, the plan stopped at a part.
            if (!IsHanding(t) && !IsBusy(t) && _jobs.Exists(j => j.Task == t.Id && j.End is null)) JobEnds(t, PlanStatus(t) is null ? null : JobEnd.Waiting);
            Commit();
            NextAsked(p.Id);
        }
    }

    /// <summary>Has one part built, and records it when the agent finished it.</summary>
    private async Task BuildPart(WorkTask part, Project p, Solution s)
    {
        var text = part.Queued;
        _inHand.Add(part.Id);
        try
        {
            if (!await RunQueued(part, p, s))
            {
                // Nothing was done for it: it was stopped before its turn came, or the agent couldn't start. It can begin another time.
                if (part is { Session: null, Edited: false, Done: false } && !IsHanding(part)) part.Queued = text;
                return;
            }
            // It waits for another feature: it is recorded when it has gone on and finished, and the plan goes on with it.
            if (IsHanding(part)) { part.Auto = true; return; }
            if (part.Done) return;
            _recordingPart.Add(part.Id);
            try { await ToggleDone(part.Id); }
            finally { _recordingPart.Remove(part.Id); }
        }
        finally { _inHand.Remove(part.Id); }
    }

    /// <summary>A part of a plan was marked as done: the plan goes on with what needed it, beside the parts it is still building.</summary>
    private async Task GoOnWithPlan(WorkTask part)
    {
        if (Task(part.PartOf) is not { } whole) return;
        if (_building.Contains(whole.Id)) _lookAgain.GetValueOrDefault(whole.Id)?.TrySetResult();
        else if (CanContinuePlan(whole)) await ContinuePlan(whole.Id);
    }

    /// <summary>The parts of a plan that agents are on, or that wait for their turn.</summary>
    private List<WorkTask> PartsAtWork(WorkTask t) => _building.Contains(t.Id) ? PartsOf(t).Where(x => _inHand.Contains(x.Id) && _running.ContainsKey(x.Id)).ToList() : [];

    /// <summary>Whether a task's plan is building parts that can be stopped.</summary>
    public bool CanStopPlan(WorkTask t) => PartsAtWork(t).Count > 0;

    /// <summary>
    /// Whether work in <paramref name="feature"/> can use <paramref name="used"/>: not itself, and not one of its parents
    /// (it has their files already). A feature under it is fine: nothing is copied into either.
    /// </summary>
    public static bool Usable(string feature, string used)
        => used != feature && !feature.StartsWith(used + "/", StringComparison.Ordinal);

    private const string NotAnotherWay = "Don't build it or something like it here either, or ask for it in another feature, even where the request asks for it, unless the user asks for it again after this; say in your reply what you left out.";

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
        // What it was to build on may have been rejected since the plan was made. A feature with nothing in it isn't used.
        var without = DoesWithout(t);
        var empty = without.Select(FeatureOf).Where(f => Safely(() => s.OwnFiles(f).Count == 0, false)).ToList();
        foreach (var x in without) text += $"\n\n“{x.Title}” in /{FeatureOf(x)} was to come before this. The user rejected it{Saying(x)}. So it isn't there: do without it. {NotAnotherWay}";
        List<string> linked;
        try
        {
            linked = s.Link(feature, t.Uses.Where(u => s.HasFeature(u) && !empty.Contains(u) && Usable(feature, u)));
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
        return await Begin(t, p, s, text, silent: t.AskedBy is not null || t.Messages.Exists(m => m.Who == "you"));
    }

    /// <summary>A task's title from what it is to do: its first line, cut short.</summary>
    private static string TitleOf(string text)
    {
        var title = text.Split('\n')[0].Trim();
        return title.Length > 80 ? title[..77].TrimEnd() + "…" : title;
    }
}
