using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Features;

/// <summary>What /feature does for the role of a feature: who works in it, what it is for, and what they should know.</summary>
[Part]
public sealed class RoleCommand(Solutions solutions, Tree tree, Places places, CommandLog log, Workers workers, Messages messages) : IFeatureVerbs
{
    public string Args => "role | agent <name | default> | model <name | default> | effort <level | default> | purpose <text | none> | note [[not] <text>] | ";

    public string Help => ". Its role: who works in it (agent, model, effort; default is as in the feature it is in, or the project), what it is for (purpose), and what they should know (note adds a note, note not takes one away); role opens them all in a dialog";

    public IEnumerable<string> Options => ["role", "agent default", .. AgentCatalog.All.Select(a => "agent " + a.Id), "model default", .. workers.CurrentAgent.Models.Select(m => "model " + m),
        "effort default", .. workers.CurrentAgent.Efforts.Select(x => "effort " + x), "purpose ", "note ", "note not "];

    public Task? Run(string verb, string rest) => verb is "role" or "agent" or "model" or "effort" or "purpose" or "note" or "notes" ? CmdRole(verb, rest) : null;

    /// <summary>/feature role, agent, model, effort, purpose and note, for the feature the prompt is in.</summary>
    private async Task CmdRole(string verb, string rest)
    {
        if (places.Here is not { IsTrunk: false } n || solutions.Proj(n.Project) is not { } p) { log.Err(places.Here is null ? "Pick a feature first: /cd <feature>" : "It is the whole project, whose agent is in its settings (/project agent): pick a feature."); return; }
        var feature = n.Feature;
        var agent = Roles.AgentOf(p, feature);
        switch (verb)
        {
            case "role":
                messages.Send(RoleMessages.EditTyped);
                return;
            case "agent":
            {
                if (rest.Length == 0) { log.Out($"/{feature}: {Roles.RoleLine(p, feature)}\n/feature agent <{string.Join(" | ", AgentCatalog.All.Select(a => a.Id))} | default>"); return; }
                var none = rest.Equals("default", StringComparison.OrdinalIgnoreCase);
                if (!none && AgentCatalog.Find(rest) is null) { log.Err($"There's no agent “{rest}”. One of: {string.Join(", ", AgentCatalog.All.Select(a => a.Id))}, default."); return; }
                Roles.RoleOf(p, feature).Agent = none ? null : AgentCatalog.Find(rest)!.Id;
                Roles.TidyRole(p, feature);
                agent = Roles.AgentOf(p, feature);
                log.Out($"/{feature}: {Roles.RoleLine(p, feature)}. New tasks there use it; tasks already started keep theirs." + (agent.Missing is { } missing ? "\n" + missing : ""));
                return;
            }
            case "model" or "effort":
            {
                if (rest.Length == 0)
                {
                    await agent.LookUp();
                    log.Out($"/{feature}: {Roles.RoleLine(p, feature)}\n/feature {verb} <{Roles.Choices(agent, verb)}>");
                    return;
                }
                var had = p.Roles.GetValueOrDefault(feature)?.Setups.GetValueOrDefault(agent.Id) ?? new AgentSetup();
                if (Roles.With(had, agent, verb, rest, out var problem) is not { } setup) { log.Err(problem!); return; }
                Roles.RoleOf(p, feature).Setups[agent.Id] = setup;
                Roles.TidyRole(p, feature);
                log.Out($"/{feature}: {Roles.RoleLine(p, feature)}");
                return;
            }
            case "purpose":
                if (rest.Length > 0) Roles.SetPurpose(p, feature, rest.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : rest);
                log.Out(tree.PurposeOf(n) is { } purpose ? $"/{feature}: {purpose}" : $"Nothing says what /{feature} is for: /feature purpose <text>");
                return;
            default:
            {
                var notes = p.Roles.GetValueOrDefault(feature)?.Notes ?? [];
                var (word, what) = Word(rest);
                if (word == "not")
                {
                    var at = int.TryParse(what, out var number) ? number - 1 : notes.FindIndex(x => x.Equals(what, StringComparison.OrdinalIgnoreCase));
                    if (at < 0 || at >= notes.Count) { log.Err($"There's no such note for /{feature}. /feature note lists them."); return; }
                    notes.RemoveAt(at);
                    Roles.TidyRole(p, feature);
                }
                else if (rest.Length > 0 && !Roles.AddNote(p, feature, rest)) { log.Out("That is noted already."); return; }
                notes = p.Roles.GetValueOrDefault(feature)?.Notes ?? [];
                log.Out(notes.Count == 0 ? $"There are no notes for /{feature}: /feature note <text> adds one." : $"Notes for work in /{feature}:\n" + string.Join('\n', notes.Select((x, i) => $"{i + 1,3}. {x}")));
                return;
            }
        }
    }
}
