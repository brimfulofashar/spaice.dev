using System.Text;
using System.Text.Json;
using AIWorkspace.App.Base;
using AIWorkspace.App.Tasks;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Projects;

/// <summary>What the agent is told and answers when it plans a project's features.</summary>
public static class FeaturePlans
{
    /// <summary>The schema of the agent's proposed features.</summary>
    public const string PlanSchema = """
        {"type":"object","properties":{"features":{"type":"array","items":{"type":"object","properties":{
        "path":{"type":"string"},"purpose":{"type":"string"},"files":{"type":"array","items":{"type":"string"}},
        "uses":{"type":"array","items":{"type":"string"}}},"required":["path","purpose","files","uses"]}}},"required":["features"]}
        """;

    /// <summary>With more top-level features than this, the agent is asked once to group them.</summary>
    public const int MostTopFeatures = 8;

    public static string PlanPrompt(string description, ProjectCode code, List<PlannedFeature> there, string? copy)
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
            .AppendLine("- " + Rules.TreeRules)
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

    public static string GroupPrompt(List<PlannedFeature> plan)
        => new StringBuilder()
            .AppendLine($"Below is a proposed tree of a solution's features. It has {plan.Count(x => x.Depth == 0)} at the top level, which is too many to find one's way in: at most {MostTopFeatures} should be there.")
            .AppendLine("Regroup it: put related features under a parent, one of them or a new one that names what they have in common. " + Rules.TreeRules)
            .AppendLine("Keep every feature, its purpose, its \"files\" and its \"uses\" (with the new paths). Don't read the folder again: everything you need is here."
                + (plan.Exists(x => x.Exists) ? " These are there already and have to keep their paths: " + string.Join(", ", plan.Where(x => x.Exists).Select(x => x.Path)) + "." : ""))
            .AppendLine().AppendLine(JsonSerializer.Serialize(new { features = plan.Select(x => new { path = x.Path, purpose = x.Purpose, files = x.Files, uses = x.Uses }) }, PlainJson))
            .AppendLine().Append("Reply with the whole tree again, as JSON only, in the same form.").ToString();

    private static readonly JsonSerializerOptions PlainJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The features there already with the proposed ones in their places; what was said of one that is there is added to it.</summary>
    public static List<PlannedFeature> Beside(List<PlannedFeature> plan, List<PlannedFeature> there)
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
    public static List<PlannedFeature> WithFilesOf(List<PlannedFeature> plan, List<PlannedFeature> before)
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
    public static string? ParentOf(string path) => path.LastIndexOf('/') is var i and > 0 ? path[..i] : null;

    /// <summary>
    /// The agent's proposed features, cleaned up: names that break ChangeGraph's rule are dropped (with what is
    /// under them), a missing parent is added, duplicates are dropped, and parents come before their sub-features.
    /// Null when the answer isn't JSON.
    /// </summary>
    public static List<PlannedFeature>? ParsePlan(string? reply)
    {
        if (JsonReply.List(reply, "features") is not { } features) return null;
        var found = new Dictionary<string, PlannedFeature>(StringComparer.Ordinal);
        var order = new List<PlannedFeature>();
        PlannedFeature At(string at)
        {
            if (found.TryGetValue(at, out var x)) return x;
            order.Add(found[at] = x = new PlannedFeature { Path = at });
            return x;
        }
        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in features)
        {
            if (JsonReply.Text(item, "path") is not { } named) continue;
            var segments = named.Trim().Trim('/').Split('/', StringSplitOptions.TrimEntries);
            if (segments.Length is 0 or > 3 || segments.Any(x => x.Length == 0 || Tree.FeatureNameProblem(x) is not null)) continue;
            if (segments[0] == "main") { segments = segments[1..]; if (segments.Length == 0) continue; }
            for (var i = 1; i < segments.Length; i++) At(string.Join('/', segments[..i]));
            var x = At(string.Join('/', segments));
            if (x.Purpose.Length == 0) x.Purpose = JsonReply.Text(item, "purpose")?.Trim() ?? "";
            // A file belongs to one feature: the first that names it.
            x.Files.AddRange(JsonReply.Texts(item, "files").Select(FileOwners.Clean).OfType<string>().Where(files.Add));
            x.Uses.AddRange(JsonReply.Texts(item, "uses").Select(u => u.Trim().Trim('/')).Select(u => u.StartsWith("main/", StringComparison.Ordinal) ? u[5..] : u));
        }
        foreach (var x in order) x.Uses = x.Uses.Distinct().Where(u => found.ContainsKey(u) && FeatureMap.Usable(x.Path, u)).ToList();
        return InTreeOrder(order);
    }
}
