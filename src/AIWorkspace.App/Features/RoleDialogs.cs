using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Features;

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

/// <summary>The dialog with a feature's role.</summary>
[Part]
public sealed class RoleDialogs(AppData data, Notices notices, Solutions solutions, CommandLog log, Navigation go)
{
    // ---------- the dialog ----------

    public RoleForm? FeatureRoleForm { get; private set; }

    /// <summary>Opens the role of a feature, to change it.</summary>
    public void BeginRole(FeatureNode n)
    {
        if (n.IsTrunk || solutions.Proj(n.Project) is not { } p) return;
        go.Edit = null;
        var role = p.Roles.GetValueOrDefault(n.Feature);
        FeatureRoleForm = new RoleForm
        {
            Project = p.Id, Feature = n.Feature, Agent = role?.Agent ?? "", Setups = new(role?.Setups ?? []),
            Purpose = p.Purposes.GetValueOrDefault(n.Feature, ""), Notes = string.Join('\n', role?.Notes ?? []),
        };
        notices.Problem = null;
        data.Refresh();
    }

    public void CancelRole()
    {
        FeatureRoleForm = null;
        notices.Problem = null;
        data.Refresh();
    }

    /// <summary>Keeps what the form says, as the commands that say the same would; those show in the chat.</summary>
    public void SaveRole()
    {
        if (FeatureRoleForm is not { } f || solutions.Proj(f.Project) is not { } p) return;
        if (f.Setups.Values.Select(x => x.Model).OfType<string>().FirstOrDefault(m => !AgentCatalog.IsModelName(m)) is { } bad) { notices.Fail(Roles.ModelProblem(bad)); return; }
        var role = p.Roles.GetValueOrDefault(f.Feature) ?? new FeatureRole();
        var agent = f.Agent.Length > 0 ? AgentCatalog.Of(f.Agent) : Roles.AgentAbove(p, f.Feature);
        var (was, now) = (role.Setups.GetValueOrDefault(agent.Id) ?? new(), f.Setups.GetValueOrDefault(agent.Id) ?? new());
        var notes = f.Notes.Split('\n').Select(x => OneLine(x, NoteLimit)).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (f.Agent != (role.Agent ?? "")) log.Add("cmd", "/feature agent " + (f.Agent.Length > 0 ? f.Agent : "default"));
        if (now.Model != was.Model) log.Add("cmd", "/feature model " + (now.Model ?? "default"));
        if (now.Effort != was.Effort) log.Add("cmd", "/feature effort " + (now.Effort ?? "default"));
        if (f.Purpose.Trim() != p.Purposes.GetValueOrDefault(f.Feature, "")) log.Add("cmd", ("/feature purpose " + (f.Purpose.Trim() is { Length: > 0 } purpose ? OneLine(purpose, 2_000) : "none")).TrimEnd());
        foreach (var note in role.Notes.Except(notes, StringComparer.OrdinalIgnoreCase)) log.Add("cmd", "/feature note not " + note);
        foreach (var note in notes.Except(role.Notes, StringComparer.OrdinalIgnoreCase)) log.Add("cmd", "/feature note " + note);
        Roles.SetPurpose(p, f.Feature, f.Purpose);
        role = Roles.RoleOf(p, f.Feature);
        (role.Agent, role.Setups, role.Notes) = (f.Agent.Length > 0 ? f.Agent : null, new(f.Setups), notes);
        Roles.TidyRole(p, f.Feature);
        FeatureRoleForm = null;
        notices.Problem = null;
        data.Commit();
    }
}
