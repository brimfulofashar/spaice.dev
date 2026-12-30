using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

/// <summary>The form of a feature's role: who works in it, what it is for, and what they should know.</summary>
public sealed class RoleForm
{
    public required string Project { get; init; }
    public required string Feature { get; init; }
    /// <summary>The coding agent's id; empty for the one of the feature it is in, or the project's.</summary>
    public string Agent { get; set; } = "";
    /// <summary>The model and effort for each agent, by its id.</summary>
    public Dictionary<string, AgentSetup> Setups { get; init; } = [];
    public string Purpose { get; set; } = "";
    /// <summary>One note per line.</summary>
    public string Notes { get; set; } = "";
}

/// <summary>
/// Each feature has a role: which agent works in it, with which model and effort, what the feature is for, and notes from
/// earlier work. Tasks there start in that role. A feature with nothing said goes by the one it is in, and then the project.
/// </summary>
public sealed partial class WorkspaceStore
{
    /// <summary>The longest a note is kept.</summary>
    private const int NoteLimit = 400;

    /// <summary>A feature and those it is in, itself first.</summary>
    private static IEnumerable<string> Upwards(string feature)
    {
        for (var at = feature; at.Length > 0; at = at.LastIndexOf('/') is var i and > 0 ? at[..i] : "") yield return at;
    }

    /// <summary>The agent new tasks in a feature work with.</summary>
    public static AgentInfo AgentOf(Project? p, string? feature)
        => p is null || feature is null ? AgentOf(p)
            : Upwards(feature).Select(f => p.Roles.GetValueOrDefault(f)?.Agent).OfType<string>().FirstOrDefault() is { } id ? Agents.Of(id) : AgentOf(p);

    /// <summary>The model and effort an agent works with in a feature (null: in the project).</summary>
    public static AgentSetup SetupOf(Project p, string? feature, AgentInfo agent)
    {
        var all = (feature is null ? [] : Upwards(feature)).Select(f => p.Roles.GetValueOrDefault(f)?.Setups.GetValueOrDefault(agent.Id))
            .Append(p.AgentSetups.GetValueOrDefault(agent.Id)).OfType<AgentSetup>().ToList();
        return new AgentSetup { Model = all.Select(x => x.Model).OfType<string>().FirstOrDefault(), Effort = all.Select(x => x.Effort).OfType<string>().FirstOrDefault() };
    }

    /// <summary>The notes for work in a feature, those of the features it is in included; its own first, the newest before the others.</summary>
    private static List<(string Feature, string Note)> NotesFor(Project p, string feature)
        => Upwards(feature).SelectMany(f => (p.Roles.GetValueOrDefault(f)?.Notes ?? []).AsEnumerable().Reverse().Select(n => (f, n))).ToList();

    /// <summary>The feature's role, to change it: made when it has none yet. <see cref="TidyRole"/> takes away one that says nothing.</summary>
    private static FeatureRole RoleOf(Project p, string feature)
        => p.Roles.TryGetValue(feature, out var role) ? role : p.Roles[feature] = new FeatureRole();

    private static void TidyRole(Project p, string feature)
    {
        if (!p.Roles.TryGetValue(feature, out var role)) return;
        foreach (var none in role.Setups.Where(x => x.Value == new AgentSetup()).Select(x => x.Key).ToList()) role.Setups.Remove(none);
        if (role is { Agent: null, Setups.Count: 0, Notes.Count: 0 }) p.Roles.Remove(feature);
    }

    /// <summary>Adds a note for whoever works in a feature next; false when it is there already.</summary>
    private static bool AddNote(Project p, string feature, string note)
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

    // ---------- the dialog ----------

    public RoleForm? FeatureRoleForm { get; private set; }

    /// <summary>Opens the role of a feature, to change it.</summary>
    public void BeginRole(FeatureNode n)
    {
        if (n.IsTrunk || Proj(n.Project) is not { } p) return;
        Edit = null;
        var role = p.Roles.GetValueOrDefault(n.Feature);
        FeatureRoleForm = new RoleForm
        {
            Project = p.Id, Feature = n.Feature, Agent = role?.Agent ?? "", Setups = new(role?.Setups ?? []),
            Purpose = p.Purposes.GetValueOrDefault(n.Feature, ""), Notes = string.Join('\n', role?.Notes ?? []),
        };
        Problem = null;
        Changed?.Invoke();
    }

    public void CancelRole()
    {
        FeatureRoleForm = null;
        Problem = null;
        Changed?.Invoke();
    }

    /// <summary>Keeps what the form says, as the commands that say the same would; those show in the chat.</summary>
    public void SaveRole()
    {
        if (FeatureRoleForm is not { } f || Proj(f.Project) is not { } p) return;
        if (f.Setups.Values.Select(x => x.Model).OfType<string>().FirstOrDefault(m => !Agents.IsModelName(m)) is { } bad) { Fail(ModelProblem(bad)); return; }
        var role = p.Roles.GetValueOrDefault(f.Feature) ?? new FeatureRole();
        var agent = f.Agent.Length > 0 ? Agents.Of(f.Agent) : AgentAbove(p, f.Feature);
        var (was, now) = (role.Setups.GetValueOrDefault(agent.Id) ?? new(), f.Setups.GetValueOrDefault(agent.Id) ?? new());
        var notes = f.Notes.Split('\n').Select(x => OneLine(x, NoteLimit)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (f.Agent != (role.Agent ?? "")) Add("cmd", "/feature agent " + (f.Agent.Length > 0 ? f.Agent : "default"));
        if (now.Model != was.Model) Add("cmd", "/feature model " + (now.Model ?? "default"));
        if (now.Effort != was.Effort) Add("cmd", "/feature effort " + (now.Effort ?? "default"));
        if (f.Purpose.Trim() != p.Purposes.GetValueOrDefault(f.Feature, "")) Add("cmd", ("/feature purpose " + (f.Purpose.Trim() is { Length: > 0 } purpose ? OneLine(purpose, 2_000) : "none")).TrimEnd());
        foreach (var note in role.Notes.Except(notes, StringComparer.OrdinalIgnoreCase)) Add("cmd", "/feature note not " + note);
        foreach (var note in notes.Except(role.Notes, StringComparer.OrdinalIgnoreCase)) Add("cmd", "/feature note " + note);
        SetPurpose(p, f.Feature, f.Purpose);
        role = RoleOf(p, f.Feature);
        (role.Agent, role.Setups, role.Notes) = (f.Agent.Length > 0 ? f.Agent : null, new(f.Setups), notes);
        TidyRole(p, f.Feature);
        FeatureRoleForm = null;
        Problem = null;
        Commit();
    }

    /// <summary>The agent a feature has when nothing is said for itself.</summary>
    public static AgentInfo AgentAbove(Project p, string feature)
        => AgentOf(p, feature.LastIndexOf('/') is var i and > 0 ? feature[..i] : null);

    private static void SetPurpose(Project p, string feature, string purpose)
    {
        purpose = OneLine(purpose, 2_000);
        if (purpose.Length > 0) p.Purposes[feature] = purpose;
        else p.Purposes.Remove(feature);
    }

    private static string ModelProblem(string model) => $"“{model}” can't be a model's name: use letters, digits and . _ - : / @ [ ], starting with a letter or digit.";

    // ---------- the commands ----------

    /// <summary>/feature role, agent, model, effort, purpose and note, for the feature the prompt is in.</summary>
    private void CmdRole(string verb, string rest)
    {
        if (Here is not { IsTrunk: false } n || Proj(n.Project) is not { } p) { Err(Here is null ? "Pick a feature first: /cd <feature>" : "It holds the releases, and nobody works there: pick a feature."); return; }
        var feature = n.Feature;
        var agent = AgentOf(p, feature);
        switch (verb)
        {
            case "role":
                BeginRole(n);
                return;
            case "agent":
            {
                if (rest.Length == 0) { Out($"/{feature}: {RoleLine(p, feature)}\n/feature agent <{string.Join(" | ", Agents.All.Select(a => a.Id))} | default>"); return; }
                var none = rest.Equals("default", StringComparison.OrdinalIgnoreCase);
                if (!none && Agents.Find(rest) is null) { Err($"There's no agent “{rest}”. One of: {string.Join(", ", Agents.All.Select(a => a.Id))}, default."); return; }
                RoleOf(p, feature).Agent = none ? null : Agents.Find(rest)!.Id;
                TidyRole(p, feature);
                agent = AgentOf(p, feature);
                Out($"/{feature}: {RoleLine(p, feature)}. New tasks there use it; tasks already started keep theirs." + (agent.Locate() is null ? $"\n{agent.Name} wasn't found on this computer. {agent.Setup}" : ""));
                return;
            }
            case "model" or "effort":
            {
                var known = verb == "model" ? agent.Models : agent.Efforts;
                if (rest.Length == 0) { Out($"/{feature}: {RoleLine(p, feature)}\n/feature {verb} <{string.Join(" | ", known)} | default>"); return; }
                var value = rest.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : known.FirstOrDefault(k => k.Equals(rest, StringComparison.OrdinalIgnoreCase)) ?? rest;
                if (verb == "effort" && value is not null && !known.Contains(value)) { Err($"{agent.Name} takes these efforts: {string.Join(", ", known)}, default."); return; }
                if (verb == "model" && value is not null && !Agents.IsModelName(value)) { Err($"“{value}” can't be a model's name."); return; }
                var role = RoleOf(p, feature);
                var setup = role.Setups.GetValueOrDefault(agent.Id) ?? new AgentSetup();
                role.Setups[agent.Id] = verb == "model" ? setup with { Model = value } : setup with { Effort = value };
                TidyRole(p, feature);
                Out($"/{feature}: {RoleLine(p, feature)}");
                return;
            }
            case "purpose":
                if (rest.Length > 0) SetPurpose(p, feature, rest.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : rest);
                Out(PurposeOf(n) is { } purpose ? $"/{feature}: {purpose}" : $"Nothing says what /{feature} is for: /feature purpose <text>");
                return;
            default:
            {
                var notes = p.Roles.GetValueOrDefault(feature)?.Notes ?? [];
                var (word, what) = Word(rest);
                if (word == "not")
                {
                    var at = int.TryParse(what, out var number) ? number - 1 : notes.FindIndex(x => x.Equals(what, StringComparison.OrdinalIgnoreCase));
                    if (at < 0 || at >= notes.Count) { Err($"There's no such note for /{feature}. /feature note lists them."); return; }
                    notes.RemoveAt(at);
                    TidyRole(p, feature);
                }
                else if (rest.Length > 0 && !AddNote(p, feature, rest)) { Out("That is noted already."); return; }
                notes = p.Roles.GetValueOrDefault(feature)?.Notes ?? [];
                Out(notes.Count == 0 ? $"There are no notes for /{feature}: /feature note <text> adds one." : $"Notes for work in /{feature}:\n" + string.Join('\n', notes.Select((x, i) => $"{i + 1,3}. {x}")));
                return;
            }
        }
    }
}
