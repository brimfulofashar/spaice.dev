using System.Text;
using System.Text.Json;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>A new project: describing it, the agent proposing its first features, and creating them.</summary>
public sealed partial class WorkspaceStore
{
    /// <summary>The key of the agent planning a new project's features.</summary>
    public const string PlanKey = "plan";

    /// <summary>The schema of the agent's proposed features.</summary>
    public const string PlanSchema = """
        {"type":"object","properties":{"features":{"type":"array","items":{"type":"object","properties":{
        "path":{"type":"string"},"purpose":{"type":"string"},"files":{"type":"array","items":{"type":"string"}},
        "uses":{"type":"array","items":{"type":"string"}}},"required":["path","purpose","files","uses"]}}},"required":["features"]}
        """;

    /// <summary>With more top-level features than this, the agent is asked once to group them.</summary>
    public const int MostTopFeatures = 8;

    /// <summary>How features go together, for whoever proposes some: the mapping of a project, a task's plan, an answer on main.</summary>
    private const string TreeRules =
        "Prefer a sub-feature over a new top-level one: group features that go together under a parent (a parent may be only that, with no files of its own), " +
        "and put a feature inside another when that is the only one it builds on. " +
        "Two levels are the rule; use a third only where the parts of a sub-feature have nothing to do with each other.";

    /// <summary>Whether the agent is planning the project's features.</summary>
    public bool Planning => _running.ContainsKey(PlanKey);

    /// <summary>Whether the project of the dialog, or its features, are being made.</summary>
    public bool Making { get; private set; }

    /// <summary>What the planning is doing now, for the dialog.</summary>
    public string PlanningNow { get; private set; } = "";

    /// <summary>
    /// Asks the agent, in one run that only reads, for the tree of the described project's features: what each is for, which
    /// of the files there belong to it, and what it uses. ChangeGraph reads the code first, so the agent gets the files and
    /// what they declare instead of having to find them. The answer is shown for review; nothing is made.
    /// </summary>
    public async Task PlanFeatures()
    {
        if (PForm is not { Step: "describe" or "review" } f || Planning || Making) return;
        var description = f.Description.Trim();
        if (description.Length == 0) { Fail("Describe the project first: what it is and what it should do."); return; }
        if (f.ProjectId is { } id && InUse(id) is { } use) { Fail(use); return; }
        var agent = Agents.Of(f.Agent);
        var s = f.Opened;
        var cancel = new CancellationTokenSource();
        _running[PlanKey] = cancel;
        Problem = null;
        Step($"Reading the code in {f.Folder}…");
        void Step(string now) { PlanningNow = now; Commit(); }

        List<PlannedFeature>? plan = null;
        string? error = null;
        try
        {
            var trunk = f.FromMain && s?.Ahead is { CanMove: true };
            var copy = s is not null && s.Head.Length > 0 && !s.IsTrunk(s.Head) ? CopyFolder((f.ProjectId ?? "new") + "-main") : null;
            f.Code = await System.Threading.Tasks.Task.Run(() =>
            {
                if (copy is not null) s!.ExportStart(copy, trunk);
                return Solution.ReadCode(f.Folder, s?.StartCommit(trunk));
            }, cancel.Token);
            Step($"{agent.Name} is planning the features…");
            var there = Existing(f);
            var asked = Task(f.Asked) is { Session: { } session } q && AgentOf(q) == agent ? session : null;
            var request = new AgentRequest(f.Folder, PlanPrompt(description, f.Code, there, copy), asked, [], AgentMode.ReadOnly, Fork: asked is not null,
                Schema: PlanSchema, Model: f.Setup.Model, Effort: f.Setup.Effort, Read: copy);
            var result = await Runner(agent).RunAsync(request, _ => { }, cancel.Token);
            plan = result.Error is null ? ParsePlan(result.Reply) : null;
            error = result.Error;
            if (plan is { Count: > 0 })
            {
                plan = Beside(plan, there);
                if (plan.Count(x => x.Depth == 0) > MostTopFeatures && plan.Exists(x => x is { Depth: 0, Exists: false }) && !cancel.IsCancellationRequested)
                {
                    Step($"{agent.Name} is grouping the features…");
                    var again = await Runner(agent).RunAsync(request with { Prompt = GroupPrompt(plan), Session = null, Fork = false }, _ => { }, cancel.Token);
                    // One more try, not a must: what came of the first is shown if this gave nothing better.
                    if (again.Error is null && ParsePlan(again.Reply) is { Count: > 0 } grouped && Beside(grouped, there) is var better
                        && better.Count(x => x.Depth == 0) < plan.Count(x => x.Depth == 0))
                        plan = WithFilesOf(better, plan);
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        _running.Remove(PlanKey);
        cancel.Dispose();
        if (PForm != f) return;   // closed meanwhile
        if (plan is null or { Count: 0 })
        {
            Fail($"{agent.Name} couldn't plan the features: " + (error ?? "its answer had no usable features."), "Try again", () => _ = PlanFeatures());
            return;
        }
        f.Plan = plan;
        f.Step = "review";
        Commit();
    }

    /// <summary>The features the form's project has already, in the order the tree shows them.</summary>
    private List<PlannedFeature> Existing(ProjectForm f)
    {
        if (f.Opened is not { } s) return [];
        var p = Proj(f.ProjectId);
        if (p is null) return s.WorkFeatures().Select(x => new PlannedFeature { Path = x.Name, Exists = true }).ToList();
        return Subtree(NodeId(p.Id, s.Trunk)).Skip(1).Select(id => Node(id)!.Feature)
            .Select(x => new PlannedFeature { Path = x, Purpose = p.Purposes.GetValueOrDefault(x, ""), Files = [.. p.Files.GetValueOrDefault(x, [])], Exists = true }).ToList();
    }

    private static string PlanPrompt(string description, ProjectCode code, List<PlannedFeature> there, string? copy)
    {
        var has = code.Files.Count > 0;
        var sb = new StringBuilder()
            .AppendLine(has ? "This folder holds a solution whose work is to be organised by feature. Its author describes it like this:" : "A new solution is being set up in this folder. Its author describes it like this:")
            .AppendLine().AppendLine(description).AppendLine()
            .AppendLine("Propose its features, as a tree. Work on the solution happens feature by feature, and a sub-feature builds on its parent. Read only: change nothing.");
        if (has)
        {
            sb.AppendLine().AppendLine("Every file there is, by folder, with the types it declares where they have other names than the file:")
                .Append(code.Outline(PlanOutline))
                .AppendLine("Go by this list: don't list the folders again, and open a file only when its name and types don't tell what it is for (a handful at most). A README or other overview is worth reading.");
            if (copy is not null) sb.AppendLine($"The folder holds one feature's version at the moment. The files as listed are in {copy}: read them there.");
            sb.AppendLine().AppendLine("Map the features the solution has now, and add those the description asks for that it doesn't have yet.");
        }
        if (there.Count > 0)
        {
            sb.AppendLine().AppendLine("These features are there already. They stay as they are: give them again only to add files to them, and propose others only for what they don't cover (check names and purposes, also in other words):");
            foreach (var x in there) sb.AppendLine($"- {x.Path}: {(x.Purpose.Length > 0 ? OneLine(x.Purpose, 200) : "no purpose given")}" + (x.Files.Count > 0 ? $" Files: {string.Join(", ", x.Files.Take(12))}{(x.Files.Count > 12 ? ", …" : "")}" : ""));
        }
        return sb.AppendLine().AppendLine("Rules:")
            .AppendLine("- Names use only letters, digits, - _ or . (no spaces), in PascalCase or kebab-case; a path separates levels with / (for example \"Checkout/Payment\"). List a parent before its sub-features.")
            .AppendLine("- " + TreeRules)
            .AppendLine($"- At most {MostTopFeatures} top-level features.")
            .AppendLine("- \"purpose\": one short sentence saying what the feature does.")
            .AppendLine("- \"files\": the files there are that mainly belong to the feature. Each file belongs to one feature: the one it is most about. Name a folder with a / at its end (\"src/Shop/\") " +
                        "for everything in it, and single files where a folder is shared; what is named most closely counts. No wildcards. Leave out what belongs to no feature (settings, licences). Empty for a feature that has no files yet.")
            .AppendLine("- \"uses\": the paths of the features, other than those it is in, that a feature without files will build on. Empty for one that has files: its code says that itself.")
            .Append("""Reply with JSON only: {"features":[{"path":"Checkout","purpose":"...","files":["src/Checkout/"],"uses":[]},{"path":"Checkout/Payment","purpose":"...","files":["src/Checkout/Pay.cs"],"uses":[]}]}""")
            .ToString();
    }

    /// <summary>How much of the prompt the list of files may take.</summary>
    private const int PlanOutline = 60_000;

    private static string GroupPrompt(List<PlannedFeature> plan)
        => new StringBuilder()
            .AppendLine($"Below is a proposed tree of a solution's features. It has {plan.Count(x => x.Depth == 0)} at the top level, which is too many to find one's way in: at most {MostTopFeatures} should be there.")
            .AppendLine("Regroup it: put related features under a parent, one of them or a new one that names what they have in common. " + TreeRules)
            .AppendLine("Keep every feature, its purpose, its \"files\" and its \"uses\" (with the new paths). Don't read the folder again: everything you need is here."
                + (plan.Exists(x => x.Exists) ? " These are there already and have to keep their paths: " + string.Join(", ", plan.Where(x => x.Exists).Select(x => x.Path)) + "." : ""))
            .AppendLine().AppendLine(JsonSerializer.Serialize(new { features = plan.Select(x => new { path = x.Path, purpose = x.Purpose, files = x.Files, uses = x.Uses }) }, PlainJson))
            .AppendLine().Append("Reply with the whole tree again, as JSON only, in the same form.").ToString();

    private static readonly JsonSerializerOptions PlainJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The features there already with the proposed ones in their places; what was said of one that is there is added to it.</summary>
    private static List<PlannedFeature> Beside(List<PlannedFeature> plan, List<PlannedFeature> there)
    {
        if (there.Count == 0) return plan;
        var all = there.Select(x => new PlannedFeature { Path = x.Path, Purpose = x.Purpose, Files = [.. x.Files], Exists = true }).ToList();
        // Branches can't differ only in case, so a name that does is the same feature.
        string Real(string path) => there.Find(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))?.Path
            ?? (path.LastIndexOf('/') is var i and > 0 ? Real(path[..i]) + path[i..] : path);
        foreach (var x in plan)
        {
            x.Path = Real(x.Path);
            x.Uses = x.Uses.Select(Real).ToList();
            if (all.Find(y => y.Path == x.Path) is not { } same) { all.Add(x); continue; }
            var taken = all.SelectMany(y => y.Files).ToHashSet(StringComparer.Ordinal);
            same.Files.AddRange(x.Files.Where(taken.Add));
            same.Uses.AddRange(x.Uses);
            if (same.Purpose.Length == 0) same.Purpose = x.Purpose;
        }
        return InTreeOrder(all);
    }

    /// <summary>A regrouped plan, with the files a feature had before when it lost them on the way.</summary>
    private static List<PlannedFeature> WithFilesOf(List<PlannedFeature> plan, List<PlannedFeature> before)
    {
        var kept = plan.SelectMany(x => x.Files).ToHashSet(StringComparer.Ordinal);
        foreach (var x in plan)
            if (before.Where(y => y.Name == x.Name).ToList() is [var was]) x.Files.AddRange(was.Files.Where(kept.Add));
        return plan;
    }

    /// <summary>Each parent, then its sub-features, in the order they are in.</summary>
    private static List<PlannedFeature> InTreeOrder(List<PlannedFeature> plan)
    {
        var output = new List<PlannedFeature>();
        void Add(string? parent)
        {
            foreach (var x in plan.Where(x => ParentOf(x.Path) == parent).ToList())
            {
                output.Add(x);
                Add(x.Path);
            }
        }
        Add(null);
        return output;
    }

    /// <summary>"A/B/C" → "A/B"; null for a top-level feature.</summary>
    private static string? ParentOf(string path) => path.LastIndexOf('/') is var i and > 0 ? path[..i] : null;

    /// <summary>
    /// The agent's proposed features, cleaned up: names that break ChangeGraph's rule are dropped (with what is
    /// under them), a missing parent is added, duplicates are dropped, and parents come before their sub-features.
    /// Null when the answer isn't JSON.
    /// </summary>
    public static List<PlannedFeature>? ParsePlan(string? reply)
    {
        if (reply is null) return null;
        int a = reply.IndexOf('{'), b = reply.LastIndexOf('}');
        if (a < 0 || b < a) return null;
        var found = new Dictionary<string, PlannedFeature>(StringComparer.Ordinal);
        var order = new List<PlannedFeature>();
        PlannedFeature At(string at)
        {
            if (found.TryGetValue(at, out var x)) return x;
            order.Add(found[at] = x = new PlannedFeature { Path = at });
            return x;
        }
        static List<string> Texts(JsonElement e, string name)
            => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
        var files = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var doc = JsonDocument.Parse(reply[a..(b + 1)]);
            if (!doc.RootElement.TryGetProperty("features", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in list.EnumerateArray())
            {
                if (!item.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.String) continue;
                var segments = p.GetString()!.Trim().Trim('/').Split('/', StringSplitOptions.TrimEntries);
                if (segments.Length is 0 or > 3 || segments.Any(x => x.Length == 0 || FeatureNameProblem(x) is not null)) continue;
                if (segments[0] == "main") { segments = segments[1..]; if (segments.Length == 0) continue; }
                var path = string.Join('/', segments);
                var purpose = item.TryGetProperty("purpose", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()!.Trim() : "";
                for (var i = 1; i < segments.Length; i++) At(string.Join('/', segments[..i]));
                var x = At(path);
                if (x.Purpose.Length == 0) x.Purpose = purpose;
                // A file belongs to one feature: the first that names it.
                x.Files.AddRange(Texts(item, "files").Select(FileOwners.Clean).OfType<string>().Where(files.Add));
                x.Uses.AddRange(Texts(item, "uses").Select(u => u.Trim().Trim('/')).Select(u => u.StartsWith("main/", StringComparison.Ordinal) ? u[5..] : u));
            }
        }
        catch (JsonException) { return null; }
        foreach (var x in order) x.Uses = x.Uses.Distinct().Where(u => found.ContainsKey(u) && Usable(x.Path, u)).ToList();
        return InTreeOrder(order);
    }

    /// <summary>
    /// Keeps or drops a proposed feature: dropping one drops what is under it; keeping one keeps the features above it.
    /// </summary>
    public void KeepPlanned(string path, bool keep)
    {
        if (PForm is not { Step: "review" } f) return;
        foreach (var x in f.Plan.Where(x => !x.Exists))
            if (keep ? path == x.Path || path.StartsWith(x.Path + "/", StringComparison.Ordinal) : x.Path == path || x.Path.StartsWith(path + "/", StringComparison.Ordinal))
                x.Keep = keep;
        Changed?.Invoke();
    }

    /// <summary>
    /// Moves a proposed feature, with what is under it: "under" another one (or main, for the top level), or "before" or
    /// "after" one, beside it. Nothing is made yet, so any place will do; one that is there already keeps its parent.
    /// </summary>
    public bool MovePlanned(string path, string where, string target)
    {
        if (PForm is not { Step: "review" } f || Planning || Making || f.Plan.Find(x => x.Path == path) is not { } x) return false;
        var top = target.Length == 0 || f.Plan.TrueForAll(y => y.Path != target);
        if (top && (where != "under" || target.Length > 0 && target != (f.Opened?.Trunk ?? "main"))) return false;
        bool In(string p, string at) => p == at || p.StartsWith(at + "/", StringComparison.Ordinal);
        if (!top && In(target, path)) return false;
        var parent = where == "under" ? top ? null : target : ParentOf(target);
        var to = parent is null ? x.Name : parent + "/" + x.Name;
        var moved = f.Plan.Where(y => In(y.Path, path)).ToList();
        if (to != path)
        {
            if (moved.Exists(y => y.Exists)) { Fail($"/{path} is there already, so it stays where it is. Only new features can be moved into another one."); return false; }
            if (f.Plan.Exists(y => string.Equals(y.Path, to, StringComparison.OrdinalIgnoreCase))) { Fail($"There is a {x.Name} there already."); return false; }
        }
        f.Plan.RemoveAll(moved.Contains);
        var at = top ? f.Plan.Count : f.Plan.FindIndex(y => y.Path == target);
        // Under a feature, or after it, is after all that is under it.
        if (!top && where != "before") while (at < f.Plan.Count && In(f.Plan[at].Path, target)) at++;
        f.Plan.InsertRange(at, moved);
        string Map(string p) => In(p, path) ? to + p[path.Length..] : p;
        foreach (var y in f.Plan) y.Uses = y.Uses.Select(Map).ToList();
        foreach (var y in moved) y.Path = Map(y.Path);
        foreach (var y in f.Plan) y.Uses.RemoveAll(u => !Usable(y.Path, u));
        // What is kept needs the features it is in now.
        if (x.Keep) foreach (var y in f.Plan.Where(y => In(x.Path, y.Path))) y.Keep = true;
        Problem = null;
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Moves a proposed feature with the keyboard: "up" or "down" among those beside it, "in" to the one above it, or "out"
    /// of the one it is in. Returns the command that amounts to, or null when it can't go there.
    /// </summary>
    public string? NudgePlanned(string path, string way)
    {
        if (PForm is not { Step: "review" } f) return null;
        var parent = ParentOf(path);
        var beside = f.Plan.Where(x => ParentOf(x.Path) == parent).Select(x => x.Path).ToList();
        var at = beside.IndexOf(path);
        (string Where, string Target)? to = way switch
        {
            "up" when at > 0 => ("before", beside[at - 1]),
            "down" when at >= 0 && at < beside.Count - 1 => ("after", beside[at + 1]),
            "in" when at > 0 => ("under", beside[at - 1]),
            "out" when parent is not null => ("after", parent),
            _ => null,
        };
        return to is { } t && MovePlanned(path, t.Where, t.Target) ? $"/project move {path} {t.Where} {t.Target}" : null;
    }

    /// <summary>Back from describing the project to its folder, name and commands.</summary>
    public void BackToDetails()
    {
        // A cloned folder has its files now, and a project that is there has its settings elsewhere: neither goes back.
        if (Making || PForm is not { Mode: "new" or "open" } f) return;
        f.Opened = null;
        UnmakeFolder(f);
        f.Step = "details";
        Changed?.Invoke();
    }

    /// <summary>Back from the review to the description, to change it and ask again.</summary>
    public void BackToDescription()
    {
        if (Making || PForm is not { } f) return;
        f.Step = "describe";
        Changed?.Invoke();
    }

    /// <summary>
    /// Creates the project: starts ChangeGraph in the folder (its files become release r0, on main), or goes on from what is
    /// there, and, when <paramref name="withPlan"/>, makes the kept features, each with its purpose and its files. For a
    /// project that is there already, only the features. In a large project that takes some seconds, so it isn't done on
    /// the window's thread; the dialog stays, and says how far it is.
    /// </summary>
    public async Task CreateProject(bool withPlan)
    {
        if (PForm is not { Step: "describe" or "review" } f || Planning || Making || Busy is not null) return;
        if (f.ProjectId is { } id && InUse(id) is { } use) { Fail(use); return; }
        var commands = f.Commands.Split('\n').Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();
        var plan = withPlan ? f.Plan.Where(x => x.Keep).ToList() : [];
        var missing = plan.Where(x => !x.Exists).Select(x => x.Path).ToList();
        var (name, folder, remote, description) = (f.Name, f.Folder, f.Remote.Trim(), f.Description.Trim());
        var ui = SynchronizationContext.Current;
        void Now(string what) => Post(ui, () => { if (Making) { Busy = what; CommitSoon(); } });
        Making = true;
        Busy = f.Opened is null ? "Starting ChangeGraph in the folder…" : "Making the features…";
        Problem = null;
        Commit();
        Solution s;
        string? start = null, failed = null;
        var made = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            s = await System.Threading.Tasks.Task.Run(() =>
            {
                var s = f.Opened ?? Solution.Init(folder);
                if (f.FromMain && s.Ahead is { CanMove: true }) start = s.StartFromTrunk();
                foreach (var path in missing)
                {
                    Now($"Making the features…  {made.Count + 1}/{missing.Count}");
                    try { s.NewFeature(path); made.Add(path); }
                    catch (CgException ex) { failed ??= $"/{path} wasn't made: {ex.Message}"; }
                }
                return s;
            });
        }
        catch (Exception ex) when (IsTrouble(ex)) { Making = false; Busy = null; Fail(ex.Message); return; }
        Making = false;
        Busy = null;
        var isNew = f.Mode != "plan";
        var p = isNew ? AddProject(name, folder, remote, commands, s, f) : Proj(f.ProjectId)!;
        var there = plan.Where(x => x.Exists || made.Contains(x.Path)).ToList();
        foreach (var x in there)
        {
            if (x.Purpose.Length > 0) p.Purposes[x.Path] = x.Purpose;
            if (x.Files.Count > 0) p.Files[x.Path] = x.Files;
            var uses = x.Uses.Where(u => there.Exists(y => y.Path == u)).ToList();
            if (uses.Count > 0) p.Links[x.Path] = p.Links.GetValueOrDefault(x.Path, []).Union(uses).ToList();
        }
        if (there.Count > 0) p.Order = there.Select(x => x.Path).Concat(p.Order).Distinct().ToList();
        if (description.Length > 0) p.Purposes[s.Trunk] = description;
        _owners.Remove(p.Id);
        _nodes = null;
        PForm = null;
        if (failed is not null) Problem = new Problem(failed);
        else if (made.Count > 0)
            Problem = new Problem((isNew ? $"Created the project with {Plural(made.Count, "feature")}." : $"Added {Plural(made.Count, "feature")}.")
                                  + (start is null ? "" : $" They start from /{s.Trunk} as it is now ({start})."), Good: true);
        Commit();
        if (p.Files.Count == 0) return;
        if (f.Code is { } code && code.Files.Count == Safely(s.StartFiles, []).Count) _code[p.Id] = (s.StartCommit(), code);
        LinksRead = ReadLinks(p, s);
    }

    /// <summary>What a feature is for, if it was planned with one; for main, what the project is.</summary>
    public string? PurposeOf(FeatureNode n) => Proj(n.Project)?.Purposes.GetValueOrDefault(n.Feature) is { Length: > 0 } p ? p : null;
}
