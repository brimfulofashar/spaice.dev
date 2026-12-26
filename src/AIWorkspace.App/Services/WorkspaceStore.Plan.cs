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
        {"type":"object","properties":{"features":{"type":"array","items":{"type":"object",
        "properties":{"path":{"type":"string"},"purpose":{"type":"string"}},"required":["path","purpose"]}}},"required":["features"]}
        """;

    /// <summary>Whether the agent is planning the new project's features.</summary>
    public bool Planning => _running.ContainsKey(PlanKey);

    /// <summary>
    /// Asks the agent (reading only, in the folder, so it sees any code already there) for a tree of features to
    /// build the described project, then shows them for review.
    /// </summary>
    public async Task PlanFeatures()
    {
        if (PForm is not { Step: "describe" or "review" } f || Planning) return;
        var description = f.Description.Trim();
        if (description.Length == 0) { Fail("Describe the project first: what it is and what it should do."); return; }
        var prompt = new StringBuilder()
            .AppendLine("A new solution is being set up in this folder. Its author describes it like this:")
            .AppendLine().AppendLine(description).AppendLine()
            .AppendLine("Propose the features to build it, as a tree. Work on the solution happens feature by feature, and a sub-feature builds on its parent.")
            .AppendLine("If the folder already has files, look at them and fit the features to what is there.")
            .AppendLine("Rules: each name uses only letters, digits, - _ or . (no spaces), in PascalCase or kebab-case; a path separates levels with / (for example \"Checkout/Payment\"); at most three levels;")
            .AppendLine("between 3 and 10 top-level features; list a parent before its sub-features; give each feature one short sentence saying what it does.")
            .Append("""Reply with JSON only: {"features":[{"path":"Checkout","purpose":"..."},{"path":"Checkout/Payment","purpose":"..."}]}""")
            .ToString();
        var agent = Agents.Of(f.Agent);
        var cancel = new CancellationTokenSource();
        _running[PlanKey] = cancel;
        Problem = null;
        Commit();
        AgentResult result;
        try
        {
            result = await Runner(agent).RunAsync(new AgentRequest(f.Folder, prompt, null, [], AgentMode.ReadOnly, Schema: PlanSchema,
                Model: f.Setup.Model, Effort: f.Setup.Effort), _ => { }, cancel.Token);
        }
        catch (Exception ex)
        {
            result = new AgentResult(null, null, ex.Message);
        }
        _running.Remove(PlanKey);
        cancel.Dispose();
        if (PForm != f) return;   // closed meanwhile
        var plan = result.Error is null ? ParsePlan(result.Reply) : null;
        if (plan is null or { Count: 0 })
        {
            Fail($"{agent.Name} couldn't plan the features: " + (result.Error ?? "its answer had no usable features.") , "Try again", () => _ = PlanFeatures());
            return;
        }
        f.Plan = plan;
        f.Step = "review";
        Commit();
    }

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
        var purposes = new Dictionary<string, string>(StringComparer.Ordinal);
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
                for (var i = 1; i < segments.Length; i++) purposes.TryAdd(string.Join('/', segments[..i]), "");
                if (!purposes.TryGetValue(path, out var had) || had.Length == 0) purposes[path] = purpose;
            }
        }
        catch (JsonException) { return null; }
        // Tree order: each parent, then its sub-features, in the order the agent gave them.
        var order = purposes.Keys.ToList();
        var output = new List<PlannedFeature>();
        void Add(string? parent)
        {
            foreach (var path in order.Where(x => (x.LastIndexOf('/') is var i and > 0 ? x[..i] : null) == parent))
            {
                output.Add(new PlannedFeature { Path = path, Purpose = purposes[path] });
                Add(path);
            }
        }
        Add(null);
        return output;
    }

    /// <summary>
    /// Keeps or drops a proposed feature: dropping one drops what is under it; keeping one keeps the features above it.
    /// </summary>
    public void KeepPlanned(string path, bool keep)
    {
        if (PForm is not { Step: "review" } f) return;
        foreach (var x in f.Plan)
            if (keep ? path == x.Path || path.StartsWith(x.Path + "/", StringComparison.Ordinal) : x.Path == path || x.Path.StartsWith(path + "/", StringComparison.Ordinal))
                x.Keep = keep;
        Changed?.Invoke();
    }

    /// <summary>Back from describing the project to its folder, name and commands.</summary>
    public void BackToDetails()
    {
        if (PForm is not { } f) return;
        UnmakeFolder(f);
        f.Step = "details";
        Changed?.Invoke();
    }

    /// <summary>Back from the review to the description, to change it and ask again.</summary>
    public void BackToDescription()
    {
        if (PForm is not { } f) return;
        f.Step = "describe";
        Changed?.Invoke();
    }

    /// <summary>
    /// Creates the folder's ChangeGraph repository (its files recorded as release r0, with the feature main) and,
    /// when <paramref name="withPlan"/>, the kept features under main, each with its purpose.
    /// </summary>
    public void CreateProject(bool withPlan)
    {
        if (PForm is not { Step: "describe" or "review" } f || Planning) return;
        var commands = f.Commands.Split('\n').Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();
        var features = withPlan ? f.Plan.Where(x => x.Keep).ToList() : [];
        Solution s;
        try
        {
            s = Solution.Init(f.Folder);
        }
        catch (Exception ex) when (ex is CgException or IOException) { Fail(ex.Message); return; }
        var made = new List<PlannedFeature>();
        string? failed = null;
        foreach (var x in features)
        {
            try
            {
                s.Change(r => r.FeatureNew("/main/" + x.Path));
                made.Add(x);
            }
            catch (CgException ex) { failed ??= $"/main/{x.Path} wasn't made: {ex.Message}"; }
        }
        var description = f.Description.Trim();
        var p = AddProject(f.Name, f.Folder, f.Remote.Trim(), commands, s, f);
        foreach (var x in made.Where(x => x.Purpose.Length > 0)) p.Purposes["main/" + x.Path] = x.Purpose;
        if (description.Length > 0) p.Purposes["main"] = description;
        _nodes = null;
        if (failed is not null) Problem = new Problem(failed);
        else if (made.Count > 0) Problem = new Problem($"Created the repository with {Plural(made.Count, "feature")} under main.", Good: true);
        Commit();
    }

    /// <summary>What a feature is for, if it was planned with one.</summary>
    public string? PurposeOf(FeatureNode n) => Proj(n.Project)?.Purposes.GetValueOrDefault(n.Feature) is { Length: > 0 } p ? p : null;
}
