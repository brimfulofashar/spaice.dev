using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Agents;

/// <summary>Each feature has a role: which agent works in it, with which model and effort, what the feature is for, and notes from earlier work. Tasks there start in that role. A feature with nothing said goes by the one it is in, and then the project.</summary>
public static class Roles
{
    /// <summary>The models, or efforts, an agent is known to take.</summary>
    public static IReadOnlyList<string> Known(AgentInfo agent, string verb) => verb == "model" ? agent.Models : agent.Efforts;

    /// <summary>What can be typed for an agent's model, or effort: "opus | sonnet | default".</summary>
    public static string Choices(AgentInfo agent, string verb)
        => string.Join(" | ", [.. Known(agent, verb) is { Count: > 0 } known ? known : verb == "model" ? ["name"] : [], "default"]);

    /// <summary>An agent's setup with another model, or effort; "default" leaves it to the agent. Null, with the reason, when it can't take that.</summary>
    public static AgentSetup? With(AgentSetup setup, AgentInfo agent, string verb, string typed, out string? problem)
    {
        var known = Known(agent, verb);
        var value = typed.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : known.FirstOrDefault(k => k.Equals(typed, StringComparison.OrdinalIgnoreCase)) ?? typed;
        problem = value is null ? null
            : verb == "effort" && !known.Contains(value) ? known.Count == 0 ? $"{agent.Name} takes no effort: only default." : $"{agent.Name} takes these efforts: {string.Join(", ", known)}, default."
            : verb == "model" && !AgentCatalog.IsModelName(value) ? $"“{value}” can't be a model's name." : null;
        return problem is not null ? null : verb == "model" ? setup with { Model = value } : setup with { Effort = value };
    }

    // ---------- which agent ----------

    /// <summary>An agent by the name people know it by at work: for local models that is the model's, since it does the work, and not the server it runs on.</summary>
    public static AgentInfo Called(AgentInfo agent, string? model)
        => agent.Server is null || model is null ? agent : agent with { Name = NameOf(model), InText = NameOf(model) };

    /// <summary>A local model's name without what only says how its file is made.</summary>
    public static string NameOf(string model) => model.EndsWith("-GGUF", StringComparison.OrdinalIgnoreCase) ? model[..^5] : model;

    /// <summary>The agent a project's new tasks work with.</summary>
    public static AgentInfo AgentOf(Project? p) => AgentCatalog.Of(p?.Agent);

    public static string AgentLine(Project p) => AgentLine(p.Agent, p.AgentSetups.GetValueOrDefault(AgentOf(p).Id) ?? new AgentSetup());

    public static string AgentLine(string? agent, AgentSetup setup)
        => $"{AgentCatalog.Of(agent).Name}, model: {setup.Model ?? "its default"}, effort: {setup.Effort ?? "its default"}";

    /// <summary>A feature and those it is in, itself first.</summary>
    private static IEnumerable<string> Upwards(string feature)
    {
        for (var at = feature; at.Length > 0; at = at.LastIndexOf('/') is var i and > 0 ? at[..i] : "") yield return at;
    }

    /// <summary>The agent new tasks in a feature work with.</summary>
    public static AgentInfo AgentOf(Project? p, string? feature)
        => p is null || feature is null ? AgentOf(p)
            : Upwards(feature).Select(f => p.Roles.GetValueOrDefault(f)?.Agent).OfType<string>().FirstOrDefault() is { } id ? AgentCatalog.Of(id) : AgentOf(p);

    /// <summary>The model and effort an agent works with in a feature (null: in the project).</summary>
    public static AgentSetup SetupOf(Project p, string? feature, AgentInfo agent)
    {
        var all = (feature is null ? [] : Upwards(feature)).Select(f => p.Roles.GetValueOrDefault(f)?.Setups.GetValueOrDefault(agent.Id))
            .Append(p.AgentSetups.GetValueOrDefault(agent.Id)).OfType<AgentSetup>().ToList();
        return new AgentSetup { Model = all.Select(x => x.Model).OfType<string>().FirstOrDefault(), Effort = all.Select(x => x.Effort).OfType<string>().FirstOrDefault() };
    }

    /// <summary>The notes for work in a feature, those of the features it is in included; its own first, the newest before the others.</summary>
    public static List<(string Feature, string Note)> NotesFor(Project p, string feature)
        => Upwards(feature).SelectMany(f => (p.Roles.GetValueOrDefault(f)?.Notes ?? []).AsEnumerable().Reverse().Select(n => (f, n))).ToList();

    /// <summary>The feature's role, to change it: made when it has none yet. <see cref="TidyRole"/> takes away one that says nothing.</summary>
    public static FeatureRole RoleOf(Project p, string feature)
        => p.Roles.TryGetValue(feature, out var role) ? role : p.Roles[feature] = new FeatureRole();

    public static void TidyRole(Project p, string feature)
    {
        if (!p.Roles.TryGetValue(feature, out var role)) return;
        foreach (var none in role.Setups.Where(x => x.Value == new AgentSetup()).Select(x => x.Key).ToList()) role.Setups.Remove(none);
        if (role is { Agent: null, Setups.Count: 0, Notes.Count: 0 }) p.Roles.Remove(feature);
    }

    /// <summary>Adds a note for whoever works in a feature next; false when it is there already.</summary>
    public static bool AddNote(Project p, string feature, string note)
    {
        note = OneLine(note, NoteLimit);
        if (note.Length == 0 || p.Roles.GetValueOrDefault(feature)?.Notes.Contains(note, StringComparer.OrdinalIgnoreCase) == true) return false;
        RoleOf(p, feature).Notes.Add(note);
        return true;
    }

    /// <summary>Who works in a feature, in a line, and why it is them.</summary>
    public static string RoleLine(Project p, string feature)
    {
        var agent = AgentOf(p, feature);
        var by = Upwards(feature).FirstOrDefault(f => p.Roles.GetValueOrDefault(f)?.Agent is not null);
        return AgentLine(agent.Id, SetupOf(p, feature, agent)) + (by is null ? " (as in the project)" : by == feature ? "" : $" (as in /{by})");
    }

    /// <summary>The agent a feature has when nothing is said for itself.</summary>
    public static AgentInfo AgentAbove(Project p, string feature)
        => AgentOf(p, feature.LastIndexOf('/') is var i and > 0 ? feature[..i] : null);

    public static void SetPurpose(Project p, string feature, string purpose)
    {
        purpose = OneLine(purpose, 2_000);
        if (purpose.Length > 0) p.Purposes[feature] = purpose;
        else p.Purposes.Remove(feature);
    }

    public static string ModelProblem(string model) => $"“{model}” can't be a model's name: use letters, digits and . _ - : / @ [ ], starting with a letter or digit.";
}
