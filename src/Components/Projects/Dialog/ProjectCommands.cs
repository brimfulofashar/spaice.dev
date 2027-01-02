using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Checks;
using spaice.dev.Features;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Projects;

/// <summary>The /project command: shows and changes the picked project. Adding one, and planning its features, is in <see cref="ProjectDialogCommands"/>.</summary>
[Part]
public sealed class ProjectCommands(AppData data, Solutions solutions, CommandLog log, CheckQueue checks, FeatureEdits features, ProjectForms forms,
    ProjectDialogCommands dialog, LocalServer server, CommandFinder finder, Messages messages) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(120, "project", "[<what> …]", "Show the project. new <name> [in <folder>], open <folder>, clone <url> <folder>, settings, rename <name>, remote <url | none>, agent <claude | codex | antigravity | local>, model <name | default>, effort <level | default>, way <as-is | new | spaice> (how it is worked on: as it is without feature branches, with features for new work, or the way spaice is built), server <address | usual> (where Lemonade runs local models, for all projects), allow|deny <command>, copy [not] <file> (into each task's folder, for one git ignores), prepare [not] <command> (run in each new one), check [not] <command> (what /test, /check and /build run; found takes those the project's files suggest), plan [<text>] (plan features for it), start [main] (where features start), remove; while adding or planning: describe <text>, suggest, keep|drop <feature>, move <feature> under|before|after <feature>, create [bare], back, cancel", CmdProject, Options),
    ];

    /// <summary>What can follow /project.</summary>
    private IEnumerable<string> Options(string typed)
    {
        var agent = Roles.AgentOf(solutions.Proj(data.U.Project));
        return ["new ", "open ", "clone ", "settings", "rename ", "remote ", .. AgentCatalog.All.Select(a => "agent " + a.Id), "model default", .. agent.Models.Select(m => "model " + m), .. Ways.All.Select(x => "way " + x.Id), "server ", "server usual",
            "effort default", .. agent.Efforts.Select(x => "effort " + x), "allow ", "deny ", "copy ", "copy not ", "prepare ", "prepare not ", "check ", "check found", "check not ", "remove", "plan", "start", "start main",
            "describe ", "suggest", .. dialog.Planned(typed), "create", "create bare", "back", "cancel"];
    }

    private Task CmdProject(string args)
    {
        var (verb, rest) = Word(args);
        if (dialog.Run(verb, rest) is { } doing) return doing;
        if (verb == "server") return Server(rest);
        var p = solutions.Proj(data.U.Project);
        if (verb is "agent" or "model" or "effort" && (p is not null || forms.PForm is not null))
        {
            if (verb == "agent") Agent(p, rest);
            else return ModelOrEffort(p, verb, rest);
        }
        else if (verb == "") Show(p);
        else if (verb == "start") Start(rest);
        else if (verb is not ("settings" or "rename" or "remote" or "way" or "agent" or "model" or "effort" or "allow" or "deny" or "copy" or "prepare" or "check" or "remove"))
            log.Err("/project [new | open | clone | settings | rename | remote | way | agent | model | effort | server | allow | deny | remove | plan | start | describe | suggest | keep | drop | move | create | back | cancel]");
        else if (p is null) log.Err("Pick a project first.");
        else if (verb == "check" && rest.Equals("found", StringComparison.OrdinalIgnoreCase)) return CheckFound(p);
        else Change(p, verb, rest);
        return Done;
    }

    private void Change(Project p, string verb, string rest)
    {
        switch (verb)
        {
            case "settings":
                messages.Send(ProjectMessages.EditSettingsTyped);
                return;
            case "rename":
                if (rest.Length == 0) log.Err("/project rename <name>");
                else p.Name = rest;
                return;
            case "remote":
                Remote(p, rest);
                return;
            case "way":
                Way(p, rest);
                return;
            case "allow" or "deny":
                Allow(p, verb, rest);
                return;
            case "copy" or "prepare" or "check":
                List(p, verb, rest);
                return;
            case "remove":
                forms.AskRemoveProject();
                log.SayAnswer();
                return;
        }
    }

    private void Show(Project? p)
    {
        if (forms.PForm is { } open) { log.Out(ProjectDialogCommands.Status(open)); return; }
        if (p is null) { log.Out(data.D.Projects.Count == 0 ? "No projects yet: /project new <name>, /project open <folder> or /project clone <url> <folder>." : "No project is picked: /cd <project>:"); return; }
        log.Out($"{p.Name}:  {p.Folder}\nGitHub: {p.Remote ?? "none (/project remote <url>)"}\nAgent: {Roles.AgentLine(p)}{(Roles.AgentOf(p).Server is null ? "" : $"\nLocal model's address: {Lemonade.Here.Shown}")}\nWorked on: {Ways.Of(p).Name} (/project way)\nAllowed commands: " + (p.Commands.Count > 0 ? string.Join(", ", p.Commands) : "none (/project allow <command>)")
            + (p.Copies.Count > 0 ? "\nCopied to each task's folder: " + string.Join(", ", p.Copies) : "") + (p.Prepare.Count > 0 ? "\nRun in each task's new folder: " + string.Join(", ", p.Prepare) : "")
            + (p.Checks.Count > 0 ? "\nBuilt and tested with: " + string.Join(", ", p.Checks) : ""));
    }

    private void Remote(Project p, string rest)
    {
        if (rest.Length == 0) { log.Out($"GitHub: {p.Remote ?? "none"}"); return; }
        var url = rest.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : rest;
        try { solutions.Sol(p.Id)?.SetRemote(url); }
        catch (CgException ex) { log.Err(ex.Message); return; }
        p.Remote = url.Length > 0 ? url : null;
        log.Out(p.Remote is null ? "No GitHub repository now." : $"GitHub: {p.Remote}");
    }

    /// <summary>/project way: how it is worked on from now on. In the open settings, once they are saved.</summary>
    private void Way(Project p, string rest)
    {
        var form = forms.PForm;
        if (form is { Mode: not "settings" }) { log.Err("A project dialog is open: finish it first, or close it with /project cancel."); return; }
        if (Ways.Find(rest) is not { } way) { log.Out(ProjectDialogCommands.WayList("How this project is worked on:", form?.Way ?? Ways.Of(p))); return; }
        if (ProjectForms.CantBe(way, solutions.Sol(p.Id)) is { } not) { log.Err(not); return; }
        if (form is not null) form.Way = way;
        else p.Way = way.Id;
        log.Out($"{way.Name}. {way.About}{(form is null ? " Agents are told with every prompt from now on." : "\nIt counts once the settings are saved.")}");
    }

    /// <summary>/project agent. While the dialog is open, it is the one being set up.</summary>
    private void Agent(Project? p, string rest)
    {
        var known = string.Join(", ", AgentCatalog.All.Select(a => a.Id));
        if (rest.Length == 0) { log.Out($"Agent: {(forms.PForm is { } shown ? Roles.AgentLine(shown.Agent, shown.Setup) : Roles.AgentLine(p!))}\nOne of: {known}"); return; }
        if (AgentCatalog.Find(rest) is not { } agent) { log.Err($"There's no agent “{rest}”. One of: {known}"); return; }
        if (forms.PForm is { } form) { form.Agent = agent.Id; log.Out($"Agent: {Roles.AgentLine(form.Agent, form.Setup)}"); return; }
        p!.Agent = agent == AgentCatalog.Claude ? null : agent.Id;
        log.Out($"Agent: {Roles.AgentLine(p)}. New tasks use it; tasks already started keep theirs." + (agent.Missing is { } missing ? "\n" + missing : ""));
    }

    /// <summary>/project server: where local models run, for all projects. While the dialog is open, it is the one in its box, kept when that is saved.</summary>
    private async Task Server(string rest)
    {
        if (rest.Length > 0 && !LocalServer.IsUsual(rest) && Lemonade.At(rest) is null) { log.Err(LocalServer.Problem(rest)); return; }
        if (rest.Length > 0 && forms.PForm is { } form)
        {
            form.Server = LocalServer.IsUsual(rest) ? Lemonade.Usual.Shown : rest;
            log.Out($"Local model's address: {form.Server}, once the dialog is saved");
            return;
        }
        if (rest.Length > 0) server.Use(rest);
        var here = Lemonade.Here;
        await here.LookUp();
        log.Out($"Local model's address: {here.Shown}, for all projects on this computer\n{here.Found}");
    }

    private async Task ModelOrEffort(Project? p, string verb, string rest)
    {
        var agent = forms.PForm is { } form ? AgentCatalog.Of(form.Agent) : Roles.AgentOf(p);
        var setup = forms.PForm?.Setup ?? p!.AgentSetups.GetValueOrDefault(agent.Id) ?? new AgentSetup();
        if (rest.Length == 0)
        {
            await agent.LookUp();
            log.Out($"{(agent.Server is null ? $"{agent.Name}'s {verb}" : verb == "model" ? "Model" : "Effort")}: {(verb == "model" ? setup.Model : setup.Effort) ?? "its default"}\n/project {verb} <{Roles.Choices(agent, verb)}>");
            return;
        }
        if (Roles.With(setup, agent, verb, rest, out var problem) is not { } now) { log.Err(problem!); return; }
        if (forms.PForm is { } open) open.Setup = now;
        else if (now == new AgentSetup()) p!.AgentSetups.Remove(agent.Id);
        else p!.AgentSetups[agent.Id] = now;
        log.Out($"Agent: {Roles.AgentLine(agent.Id, now)}");
    }

    private void Allow(Project p, string verb, string rest)
    {
        if (rest.Length == 0) { log.Err($"/project {verb} <command>, e.g. /project {verb} npm test"); return; }
        var had = p.Commands.Any(c => c.Equals(rest, StringComparison.OrdinalIgnoreCase));
        if (verb == "allow" && !had) p.Commands.Add(rest);
        if (verb == "deny") p.Commands.RemoveAll(c => c.Equals(rest, StringComparison.OrdinalIgnoreCase));
        log.Out("Allowed commands: " + (p.Commands.Count > 0 ? string.Join(", ", p.Commands) : "none"));
    }

    /// <summary>/project copy, prepare and check: adds to the list, or with "not" takes from it.</summary>
    private void List(Project p, string verb, string rest)
    {
        var list = verb switch { "copy" => p.Copies, "prepare" => p.Prepare, _ => p.Checks.ToList() };
        var (stop, what) = Word(rest);
        var off = stop.Equals("not", StringComparison.OrdinalIgnoreCase);
        if (off) rest = what;
        if (verb != "copy" && rest.Length > 0 && !off && PlainCommand.Problem(rest) is { } no) { log.Err(Cap(no)); return; }
        if (off) list.RemoveAll(c => c.Equals(rest, StringComparison.OrdinalIgnoreCase));
        else if (rest.Length > 0 && !list.Contains(rest)) list.Add(rest);
        if (verb == "check")
        {
            checks.SetChecks(p, list);
            log.Out(CheckedWith(p));
            return;
        }
        log.Out((verb == "copy" ? "Copied to each task's folder: " : "Run in each task's new folder: ")
            + (list.Count > 0 ? string.Join(", ", list) : verb == "copy" ? "nothing (/project copy <file or folder>, for one git ignores)" : "nothing (/project prepare <command>)"));
    }

    private static string CheckedWith(Project p)
        => p.Checks.Count > 0 ? $"Built and tested with: {string.Join(", ", p.Checks)}. /test runs them on the picked task, /check on this feature."
            : BuildsWith.Commands(p) is { Count: > 0 } allowed ? $"Built and tested with the allowed commands for that: {string.Join(", ", allowed)}."
            : "There is nothing to build and test with: /project check <command>, e.g. /project check dotnet test, or /project check found for those the project's files suggest";

    /// <summary>/project check found: builds and tests with what the project's files say, besides what is there.</summary>
    private async Task CheckFound(Project p)
    {
        var found = await finder.Of(p);
        if (found.Count == 0) { log.Err("The project's files don't say how it is built or tested: spaice knows .NET, Node and Rust. Name the commands: /project check <command>"); return; }
        checks.SetChecks(p, p.Checks.Union(found).ToList());
        log.Out(CheckedWith(p));
        data.Commit();
    }

    /// <summary>/project start: says where features start; with main (or, while adding a project, r0) it says where they should.</summary>
    private void Start(string where)
    {
        var form = forms.PForm is { Opened: not null } f ? f : null;
        if ((form?.Opened ?? solutions.Sol(data.U.Project)) is not { } s) { log.Err("Pick a project first."); return; }
        if (form is null && !Ways.Of(solutions.Proj(data.U.Project)).HasFeatures) { log.Err(Ways.NoFeatures); return; }
        var ahead = Safely(() => s.Ahead, null);
        if (where.Length == 0)
        {
            log.Out(ahead is null ? $"Features start from {s.StartName}, the original code; /{s.Trunk} has nothing newer." : FeatureMap.AheadText(ahead, s.Trunk) + (ahead.CanMove ? $" /project start {s.Trunk}" : ""));
            return;
        }
        var trunk = where.Trim('/').Equals(s.Trunk, StringComparison.OrdinalIgnoreCase);
        if (!trunk && !where.Equals(s.StartName, StringComparison.OrdinalIgnoreCase)) { log.Err($"/project start [{s.Trunk}]"); return; }
        if (ahead is null) { log.Out($"Features start from {s.StartName}, and /{s.Trunk} has nothing newer."); return; }
        if (trunk && !ahead.CanMove) { log.Err(FeatureMap.AheadText(ahead, s.Trunk)); return; }
        if (form is not null)
        {
            form.FromMain = trunk;
            log.Out(trunk ? $"Features will start from /{s.Trunk} as it is now." : $"Features will start from {ahead.Start}.");
        }
        else if (trunk) _ = features.StartFromMain(data.U.Project!);
        else log.Out($"Features start from {s.StartName} already.");
    }
}
