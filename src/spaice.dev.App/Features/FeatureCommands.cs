using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Checks;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Features;

/// <summary>The commands for features.</summary>
[Part]
public sealed class FeatureCommands(AppData data, Notices notices, Solutions solutions, Tree tree, TaskBook book, Places places, CommandLog log, Workers workers, FeatureMap map,
    FeatureChecks checks, FeatureEdits features, Messages messages, Finder finder) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(130, "feature", "[new <name> | rename <name> | move <up | down | first | last | before|after <feature>> | role | agent <name | default> | model <name | default> | effort <level | default> | purpose <text | none> | note [[not] <text>] | delete]", "Show the feature, add a sub-feature, rename or delete it, or change its place among those beside it. Its role: who works in it (agent, model, effort; default is as in the feature it is in, or the project), what it is for (purpose), and what they should know (note adds a note, note not takes one away); role opens them all in a dialog", CmdFeature, FeatureOptions),
        new(140, "assign", "[<file or folder/> <feature | none>]", "List the files that belong to this feature, or say which feature a file or folder belongs to", CmdAssign, AssignOptions),
    ];

    private IEnumerable<string> FeatureOptions(string typed)
        => ["new ", "rename ", "move up", "move down", "move first", "move last", "move before ", "move after ", "delete", "role", "agent default", .. AgentCatalog.All.Select(a => "agent " + a.Id),
            "model default", .. workers.CurrentAgent.Models.Select(m => "model " + m), "effort default", .. workers.CurrentAgent.Efforts.Select(x => "effort " + x), "purpose ", "note ", "note not "];

    private IEnumerable<string> AssignOptions(string typed)
        => typed.IndexOf(' ') is > 0 and var file ? finder.CdOptions("/").Where(o => !o.EndsWith(':')).Append("none").Select(o => $"{typed[..file]} {o}")
            : Safely(() => solutions.Sol(data.U.Project)?.StartFiles(), null) ?? [];

    // ---------- features ----------

    private Task CmdFeature(string args)
    {
        var (verb, rest) = Word(args);
        if (data.U.Project is not { } pid) { log.Err("Pick a project first: /cd <project>:"); return Done; }
        var n = places.Here;
        switch (verb)
        {
            case "":
                if (n is null) { log.Err("No feature is picked: /cd <feature>"); return Done; }
                var purpose = solutions.Proj(pid)?.Purposes.GetValueOrDefault(n.Feature);
                log.Out($"/{n.Feature}" + (purpose is { Length: > 0 } ? $"\n{purpose}" : "")
                    + (solutions.Proj(pid) is { } in_ && !n.IsTrunk ? $"\n{Roles.RoleLine(in_, n.Feature)}" + (in_.Roles.GetValueOrDefault(n.Feature)?.Notes.Count is > 0 and var many ? $"\n{Plural(many, "note")} (/feature note)" : "") : "")
                    + $"\n{Plural(tree.Kids(n.Id).Count(), "sub-feature")}, {Plural(data.D.Tasks.Count(t => t.Node == n.Id), "task")}"
                    + (solutions.Proj(pid) is { } its && checks.CheckText(its, n.Feature) is { } check ? "\n" + check : ""));
                return Done;
            case "new":
                if (rest.Length == 0) { log.Err("/feature new <name>"); return Done; }
                if (Tree.FeatureNameProblem(rest) is { } bad) { log.Err(bad); return Done; }
                features.NewFeature((n ?? tree.RootOf(pid))?.Id, rest);
                return Done;
            case "rename":
                if (n is not { Parent: not null }) { log.Err(n is null ? "Pick a feature first: /cd <feature>" : $"/{n.Feature} holds the releases: it can't be renamed."); return Done; }
                if (rest.Length == 0) { log.Err("/feature rename <name>"); return Done; }
                if (Tree.FeatureNameProblem(rest) is { } bad2) { log.Err(bad2); return Done; }
                features.RenameFeature(n.Id, rest);
                return Done;
            case "delete":
                if (n is not { Parent: not null }) { log.Err(n is null ? "Pick a feature first: /cd <feature>" : $"/{n.Feature} holds the releases: it can't be deleted."); return Done; }
                features.AskDeleteNode(n);
                log.SayAnswer();
                return Done;
            case "move":
            {
                if (n is not { Parent: { } above }) { log.Err(n is null ? "Pick a feature first: /cd <feature>" : $"/{n.Feature} holds the releases: it stays at the top."); return Done; }
                var (where, other) = Word(rest);
                var beside = where is "before" or "after" ? finder.ResolveFeature(pid, tree.Node(above), other, out _) : null;
                if (where is not ("up" or "down" or "first" or "last" or "before" or "after") || where is "before" or "after" && beside is null)
                { log.Err("/feature move <up | down | first | last | before <feature> | after <feature>>, among the features beside it"); return Done; }
                if (beside is not null && beside.Parent != above) { log.Err($"/{beside.Feature} is in another feature. This changes the order only: a feature that is made stays under its parent."); return Done; }
                if (!map.MoveFeature(n.Id, where, beside?.Id)) { log.Out($"/{n.Feature} is there already."); return Done; }
                log.Out("In this order: " + string.Join(", ", tree.Kids(above).Select(k => k.Name)));
                return Done;
            }
            case "role" or "agent" or "model" or "effort" or "purpose" or "note" or "notes":
                return CmdRole(verb, rest);
            default:
                log.Err("/feature [new <name> | rename <name> | move <up | down | first | last | before <feature> | after <feature>> | role | agent <name> | model <name> | effort <level> | purpose <text> | note [not] <text> | delete]");
                return Done;
        }
    }

    /// <summary>/assign: which files belong to the picked feature; with a file or folder and a feature, gives it to that one.</summary>
    private Task CmdAssign(string args)
    {
        if (data.U.Project is not { } pid || solutions.Sol(pid) is not { } s) { log.Err("Pick a project first: /cd <project>:"); return Done; }
        var words = PlainCommand.Split(args);
        if (words.Count == 0)
        {
            if (places.Here is not { } n) { log.Err("Pick a feature first: /cd <feature>"); return Done; }
            var files = map.FilesUnder(n);
            log.Out(files.Count == 0 ? (n.IsTrunk ? "Every file belongs to a feature." : $"No files belong to /{n.Feature}. /assign <file or folder/> <feature> gives it some.")
                : (n.IsTrunk ? $"{Plural(files.Count, "file belongs", "files belong")} to no feature:\n" : $"{Plural(files.Count, "file belongs", "files belong")} to /{n.Feature}:\n")
                  + string.Join("\n", files.Take(60).Select(f => "  " + f.Path + (f.Feature != n.Feature ? $"   /{f.Feature}" : ""))) + (files.Count > 60 ? $"\n  and {files.Count - 60} more" : ""));
            return Done;
        }
        if (words.Count == 1 && data.U.File is not null && book.Task(data.U.Task) is null) words.Insert(0, data.U.File);
        if (words.Count != 2) { log.Err("/assign <file or folder/> <feature | none>"); return Done; }
        var to = words[1].Equals("none", StringComparison.OrdinalIgnoreCase) ? s.Trunk : finder.ResolveFeature(pid, null, words[1], out var error)?.Feature;
        if (to is null) { log.Err($"There is no feature “{words[1]}”."); return Done; }
        notices.Problem = null;
        if (!map.Assign(pid, words[0], to)) { log.Err(notices.Problem?.Text ?? "It can't go there."); return Done; }
        log.Out(s.IsTrunk(to) ? $"{words[0]} belongs to no feature now." : $"{words[0]} belongs to /{to} now. Only the label changed: the code stays where it is.");
        return Done;
    }

    // ---------- the commands ----------

    /// <summary>/feature role, agent, model, effort, purpose and note, for the feature the prompt is in.</summary>
    private async Task CmdRole(string verb, string rest)
    {
        if (places.Here is not { IsTrunk: false } n || solutions.Proj(n.Project) is not { } p) { log.Err(places.Here is null ? "Pick a feature first: /cd <feature>" : "It holds the releases, and nobody works there: pick a feature."); return; }
        var feature = n.Feature;
        var agent = Roles.AgentOf(p, feature);
        switch (verb)
        {
            case "role":
                messages.Send(FeatureMessages.EditRoleTyped);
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
