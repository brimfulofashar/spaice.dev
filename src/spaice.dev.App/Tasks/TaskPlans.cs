using System.Text.Json;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using VersionControl.Engine;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Tasks;

/// <summary>What the agent answers when it plans a new task: the parts, what each needs, and in which order they are built.</summary>
public static class TaskPlans
{
    /// <summary>The schema of the agent's plan for a new task.</summary>
    public const string TaskPlanSchema = """
        {"type":"object","properties":{"name":{"type":"string"},"parts":{"type":"array","items":{"type":"object","properties":{
        "feature":{"type":"string"},"name":{"type":"string"},"new":{"type":"boolean"},"purpose":{"type":"string"},"work":{"type":"string"},
        "files":{"type":"array","items":{"type":"string"}},"uses":{"type":"array","items":{"type":"string"}}},"required":["feature","work"]}}},"required":["name","parts"]}
        """;

    /// <summary>Whether a plan does more than work in the task's own feature: other parts, new features, or features to use.</summary>
    public static bool Spreads(List<PlanPart> parts) => parts.Count > 1 || parts.Any(x => x.New || x.Uses.Count > 0);

    /// <summary>
    /// The agent's plan, checked: features as full paths (main, which holds no work, taken off the front; work for main
    /// itself is the task's own), names ChangeGraph takes, a new feature's missing parents added, uses only of features in
    /// the solution or the plan and not the part's own parents; parts in build order (a part before those that use it),
    /// the task's own feature last. Null without JSON.
    /// </summary>
    public static List<PlanPart>? ParseTaskPlan(string? reply, string feature, IReadOnlySet<string> features, string trunk = "main")
    {
        if (JsonReply.List(reply, "parts") is not { } items) return null;

        string? Path(string? raw)
        {
            var path = (raw ?? "").Trim().Trim('/');
            if (path.Length == 0) return null;
            if (features.Contains(path)) return path;
            if (path == trunk) return feature;
            if (path.StartsWith(trunk + "/", StringComparison.Ordinal)) path = path[(trunk.Length + 1)..];
            if (path == Repository.LatestBranch) return null;   // ChangeGraph's own branch
            var segments = path.Split('/');
            return segments.Any(x => x.Length == 0 || Tree.FeatureNameProblem(x) is not null) ? null : path;
        }
        static string Str(JsonElement e, string name) => JsonReply.Text(e, name)?.Trim() ?? "";

        var list = new List<PlanPart>();
        foreach (var e in items)
        {
            if (Path(Str(e, "feature")) is not { } path) continue;
            var uses = JsonReply.Texts(e, "uses").Select(Path).OfType<string>().ToList();
            var work = Str(e, "work");
            var name = TaskNames.Clean(Str(e, "name")) ?? "";
            var files = JsonReply.Texts(e, "files").Select(FileOwners.Clean).OfType<string>().Distinct().ToList();
            if (list.FirstOrDefault(x => x.Feature == path) is { } same)
            {
                same.Work = (same.Work + "\n" + work).Trim();
                same.Uses = same.Uses.Union(uses).ToList();
                same.Files = same.Files.Union(files).ToList();
                continue;
            }
            list.Add(new PlanPart { Feature = path, New = !features.Contains(path), Purpose = Str(e, "purpose"), Name = name, Work = work, Uses = uses, Files = files });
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
            x.Uses = x.Uses.Distinct().Where(f => known.Contains(f) && FeatureMap.Usable(x.Feature, f)).ToList();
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
    public static List<PlanPart> Needs(List<PlanPart> plan, PlanPart part)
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
}
