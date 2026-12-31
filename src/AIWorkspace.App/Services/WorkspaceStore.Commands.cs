using System.Globalization;
using System.Text;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

// The commands for everything else the blades let you click: projects, features, tasks, ticks, the period, the files
// view, versions, the diff, questions, problems and the blades themselves. Each does what its button does, so a click
// and its command can't drift apart.
public sealed partial class WorkspaceStore
{
    private List<string> _listedVersions = [];

    /// <summary>"rename My task" → ("rename", "My task"). The word is lower case; the rest is trimmed.</summary>
    private static (string Verb, string Tail) Word(string args)
    {
        var a = args.Trim();
        var i = a.IndexOf(' ');
        return i < 0 ? (a.ToLowerInvariant(), "") : (a[..i].ToLowerInvariant(), a[(i + 1)..].Trim());
    }

    private static string Unquote(string s) => s.Trim().Trim('"');

    /// <summary>After a command that asks first: says how to answer.</summary>
    private void SayAnswer()
    {
        if (Confirm is { } c) Out($"{c.Title}: {c.Text}\nAnswer with /yes or /no.");
    }

    // ---------- projects ----------

    internal async Task CmdProject(string args)
    {
        var (verb, rest) = Word(args);
        var p = Proj(U.Project);
        switch (verb)
        {
            case "":
                if (PForm is { } open) { Out(FormStatus(open)); return; }
                if (p is null) { Out(D.Projects.Count == 0 ? "No projects yet: /project new <name>, /project open <folder> or /project clone <url> <folder>." : "No project is picked: /cd <project>:"); return; }
                Out($"{p.Name}:  {p.Folder}\nGitHub: {p.Remote ?? "none (/project remote <url>)"}\nAgent: {AgentLine(p)}\nAllowed commands: " + (p.Commands.Count > 0 ? string.Join(", ", p.Commands) : "none (/project allow <command>)")
                    + (p.Copies.Count > 0 ? "\nCopied to each task's folder: " + string.Join(", ", p.Copies) : "") + (p.Prepare.Count > 0 ? "\nRun in each task's new folder: " + string.Join(", ", p.Prepare) : "")
                    + (p.Checks.Count > 0 ? "\nChecked after each recorded task with: " + string.Join(", ", p.Checks) : ""));
                return;

            case "new":
                BeginProjectForm("new");
                if (rest.Length == 0) { Out("Name it in the dialog, or: /project new <name> [in <folder>]"); return; }
                var at = rest.LastIndexOf(" in ", StringComparison.OrdinalIgnoreCase);
                PForm!.Name = at < 0 ? rest : rest[..at].Trim();
                if (at >= 0) PForm.Location = Unquote(rest[(at + 4)..]);
                Changed?.Invoke();   // the dialog's boxes show them first, as if typed: a box going away keeps what it shows
                SaveProjectForm();
                if (PForm is { Step: "describe" } made) Out($"Made {made.Folder}. Describe it: /project describe <what it is and does>, or /project create bare.");
                return;

            case "open":
                BeginProjectForm("open");
                if (rest.Length == 0) { Out("Choose the folder in the dialog, or: /project open <folder>"); return; }
                PickedFolder(Unquote(rest));
                SaveProjectForm();
                if (PForm is { Step: "describe" } now)
                    Out((now.Opened is null ? "ChangeGraph hasn't started in it yet. " : "It has no features yet. ") + "Describe it: /project describe <what it is and does>, or /project create bare."
                        + (AheadOfForm is { CanMove: true } newer ? $"\n{AheadText(newer, now.Opened!.Trunk)} They will, unless you say /project start {newer.Start}." : ""));
                return;

            case "plan":
                BeginProjectForm("plan");
                if (PForm is not { Mode: "plan" } planning) return;
                if (rest.Length > 0) goto case "describe";
                Out(planning.Description.Length > 0
                    ? "Described as: " + OneLine(planning.Description, 300) + "\n/project suggest has features planned from that; /project describe <text> changes it."
                    : "Describe it: /project describe <what it is and does>.");
                return;

            case "start":
                CmdStart(rest);
                return;

            case "clone":
            {
                var parts = PlainCommand.Split(rest);
                BeginProjectForm("clone");
                if (parts.Count == 0) { Out("Fill in the dialog, or: /project clone <url> <folder>"); return; }
                PForm!.Remote = parts[0];
                if (parts.Count > 1)
                {
                    PForm.Folder = string.Join(" ", parts.Skip(1));
                    PForm.Name = Path.GetFileName(PForm.Folder.TrimEnd('\\', '/'));
                    Changed?.Invoke();
                    SaveProjectForm();
                }
                else Out("Choose the folder to clone into in the dialog, or: /project clone <url> <folder>");
                return;
            }

            case "settings":
                if (p is null) { Err("Pick a project first."); return; }
                BeginProjectForm("settings");
                return;

            case "rename":
                if (p is null) { Err("Pick a project first."); return; }
                if (rest.Length == 0) { Err("/project rename <name>"); return; }
                p.Name = rest;
                return;

            case "remote":
                if (p is null) { Err("Pick a project first."); return; }
                if (rest.Length == 0) { Out($"GitHub: {p.Remote ?? "none"}"); return; }
                var url = rest.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : rest;
                try { Sol(p.Id)?.SetRemote(url); }
                catch (CgException ex) { Err(ex.Message); return; }
                p.Remote = url.Length > 0 ? url : null;
                Out(p.Remote is null ? "No GitHub repository now." : $"GitHub: {p.Remote}");
                return;

            case "agent":
            {
                if (rest.Length == 0)
                {
                    if (p is null && PForm is null) { Err("Pick a project first."); return; }
                    Out($"Agent: {(PForm is { } shown ? AgentLine(shown.Agent, shown.Setup) : AgentLine(p!))}\nOne of: {string.Join(", ", Agents.All.Select(a => a.Id))}");
                    return;
                }
                if (Agents.Find(rest) is not { } agent) { Err($"There's no agent “{rest}”. One of: {string.Join(", ", Agents.All.Select(a => a.Id))}"); return; }
                // While the dialog is open, it is the one being set up.
                if (PForm is { } form) { form.Agent = agent.Id; Out($"Agent: {AgentLine(form.Agent, form.Setup)}"); return; }
                if (p is null) { Err("Pick a project first."); return; }
                p.Agent = agent == Agents.Claude ? null : agent.Id;
                Out($"Agent: {AgentLine(p)}. New tasks use it; tasks already started keep theirs." + (agent.Locate() is null ? $"\n{agent.Name} wasn't found on this computer. {agent.Setup}" : ""));
                return;
            }

            case "model" or "effort":
            {
                if (p is null && PForm is null) { Err("Pick a project first."); return; }
                var agent = PForm is { } form ? Agents.Of(form.Agent) : AgentOf(p);
                var setup = PForm?.Setup ?? p!.AgentSetups.GetValueOrDefault(agent.Id) ?? new AgentSetup();
                var known = verb == "model" ? agent.Models : agent.Efforts;
                if (rest.Length == 0) { Out($"{agent.Name}'s {verb}: {(verb == "model" ? setup.Model : setup.Effort) ?? "its default"}\n/project {verb} <{string.Join(" | ", known)} | default>"); return; }
                var value = rest.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : known.FirstOrDefault(k => k.Equals(rest, StringComparison.OrdinalIgnoreCase)) ?? rest;
                if (verb == "effort" && value is not null && !known.Contains(value)) { Err($"{agent.Name} takes these efforts: {string.Join(", ", known)}, default."); return; }
                if (verb == "model" && value is not null && !Agents.IsModelName(value)) { Err($"“{value}” can't be a model's name."); return; }
                setup = verb == "model" ? setup with { Model = value } : setup with { Effort = value };
                if (PForm is { } open2) open2.Setup = setup;
                else if (setup == new AgentSetup()) p!.AgentSetups.Remove(agent.Id);
                else p!.AgentSetups[agent.Id] = setup;
                Out($"Agent: {AgentLine(agent.Id, setup)}");
                return;
            }

            case "allow" or "deny":
                if (p is null) { Err("Pick a project first."); return; }
                if (rest.Length == 0) { Err($"/project {verb} <command>, e.g. /project {verb} npm test"); return; }
                var had = p.Commands.Any(c => c.Equals(rest, StringComparison.OrdinalIgnoreCase));
                if (verb == "allow" && !had) p.Commands.Add(rest);
                if (verb == "deny") p.Commands.RemoveAll(c => c.Equals(rest, StringComparison.OrdinalIgnoreCase));
                Out("Allowed commands: " + (p.Commands.Count > 0 ? string.Join(", ", p.Commands) : "none"));
                return;

            case "copy" or "prepare" or "check":
            {
                if (p is null) { Err("Pick a project first."); return; }
                var list = verb switch { "copy" => p.Copies, "prepare" => p.Prepare, _ => p.Checks.ToList() };
                var (stop, what) = Word(rest);
                var off = stop.Equals("not", StringComparison.OrdinalIgnoreCase);
                if (off) rest = what;
                if (verb != "copy" && rest.Length > 0 && !off && PlainCommand.Problem(rest) is { } no) { Err(Cap(no)); return; }
                if (off) list.RemoveAll(c => c.Equals(rest, StringComparison.OrdinalIgnoreCase));
                else if (rest.Length > 0 && !list.Contains(rest)) list.Add(rest);
                if (verb == "check")
                {
                    SetChecks(p, list);
                    Out(list.Count > 0 ? $"Checked after each recorded task with: {string.Join(", ", list)}. /check checks this feature now." : "Features aren't checked: /project check <command>, e.g. /project check dotnet test");
                    return;
                }
                Out((verb == "copy" ? "Copied to each task's folder: " : "Run in each task's new folder: ")
                    + (list.Count > 0 ? string.Join(", ", list) : verb == "copy" ? "nothing (/project copy <file or folder>, for one git ignores)" : "nothing (/project prepare <command>)"));
                return;
            }

            case "remove":
                if (p is null) { Err("Pick a project first."); return; }
                AskRemoveProject();
                SayAnswer();
                return;

            case "describe":
                if (PForm is null && p is not null && rest.Length > 0) BeginProjectForm("plan");
                if (PForm is not { Step: "describe" or "review" } f) { Err("Pick a project, or start one: /project new <name> or /project open <folder>."); return; }
                if (rest.Length == 0) { Err("/project describe <what the project is and what it should do>"); return; }
                f.Step = "describe";
                f.Description = rest;
                Changed?.Invoke();
                Out(Agents.Of(f.Agent).Name + " is reading the folder and planning the features…");
                Commit();
                await PlanFeatures();
                if (PForm is { Step: "review" } r) Out(PlanList(r));
                return;

            case "suggest":
                if (PForm is not { Step: "describe" or "review" }) { Err("Describe the project first: /project describe <text>"); return; }
                await PlanFeatures();
                if (PForm is { Step: "review" } again) Out(PlanList(again));
                return;

            case "keep" or "drop":
                if (PForm is not { Step: "review" } review) { Err("There are no proposed features to keep or drop."); return; }
                var path = rest.Trim('/');
                if (path.StartsWith("main/", StringComparison.OrdinalIgnoreCase)) path = path[5..];
                var x = review.Plan.FirstOrDefault(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
                if (x is null) { Err($"No proposed feature “{rest}”. " + PlanList(review)); return; }
                KeepPlanned(x.Path, verb == "keep");
                Out(PlanList(review));
                return;

            case "move":
            {
                if (PForm is not { Step: "review" } r2) { Err("There are no proposed features to move. For one that is there: /feature move."); return; }
                var words = PlainCommand.Split(rest);
                var how = words.Count == 3 ? words[1].ToLowerInvariant() : "";
                if (how is not ("under" or "before" or "after")) { Err("/project move <feature> <under | before | after> <feature | main>"); return; }
                string? Planned(string name)
                {
                    name = name.Trim('/');
                    if (name.StartsWith("main/", StringComparison.OrdinalIgnoreCase)) name = name[5..];
                    return r2.Plan.Find(y => y.Path.Equals(name, StringComparison.OrdinalIgnoreCase))?.Path;
                }
                if (Planned(words[0]) is not { } what) { Err($"No proposed feature “{words[0]}”. " + PlanList(r2)); return; }
                var into = Planned(words[2]) ?? (words[2].Trim('/').ToLowerInvariant() is "main" or "" ? "main" : null);
                if (into is null) { Err($"No proposed feature “{words[2]}”. " + PlanList(r2)); return; }
                Problem = null;
                if (!MovePlanned(what, how, into)) { Err(Problem?.Text ?? $"/{what} can't go {how} /{into}."); return; }
                Out(PlanList(r2));
                return;
            }

            case "create":
                if (PForm is not { Step: "describe" or "review" } c) { Err("Start one first: /project new <name> or /project open <folder>."); return; }
                var bare = rest.Equals("bare", StringComparison.OrdinalIgnoreCase) || c.Step == "describe";
                await CreateProject(!bare);
                return;

            case "back":
                if (PForm is not { } b) { Err("No project dialog is open."); return; }
                if (b.Step == "review") BackToDescription();
                else if (b.Step == "describe") BackToDetails();
                else CancelProjectForm();
                return;

            case "cancel":
                if (PForm is null) { Err("No project dialog is open."); return; }
                CancelProjectForm();
                return;

            default:
                Err("/project [new | open | clone | settings | rename | remote | agent | model | effort | allow | deny | remove | plan | start | describe | suggest | keep | drop | move | create | back | cancel]");
                return;
        }
    }

    /// <summary>What the main of the project being added has that its features wouldn't start with.</summary>
    public TrunkAhead? AheadOfForm => PForm?.Opened is { } s ? Safely(() => s.Ahead, null) : null;

    /// <summary>/project start: says where features start; with main (or, while adding a project, r0) it says where they should.</summary>
    private void CmdStart(string where)
    {
        var form = PForm is { Opened: not null } f ? f : null;
        if ((form?.Opened ?? Sol(U.Project)) is not { } s) { Err("Pick a project first."); return; }
        var ahead = Safely(() => s.Ahead, null);
        if (where.Length == 0)
        {
            Out(ahead is null ? $"Features start from {s.StartName}, the original code; /{s.Trunk} has nothing newer." : AheadText(ahead, s.Trunk) + (ahead.CanMove ? $" /project start {s.Trunk}" : ""));
            return;
        }
        var trunk = where.Trim('/').Equals(s.Trunk, StringComparison.OrdinalIgnoreCase);
        if (!trunk && !where.Equals(s.StartName, StringComparison.OrdinalIgnoreCase)) { Err($"/project start [{s.Trunk}]"); return; }
        if (ahead is null) { Out($"Features start from {s.StartName}, and /{s.Trunk} has nothing newer."); return; }
        if (trunk && !ahead.CanMove) { Err(AheadText(ahead, s.Trunk)); return; }
        if (form is not null)
        {
            form.FromMain = trunk;
            Out(trunk ? $"Features will start from /{s.Trunk} as it is now." : $"Features will start from {ahead.Start}.");
        }
        else if (trunk) _ = StartFromMain(U.Project!);
        else Out($"Features start from {s.StartName} already.");
    }

    private static string AgentLine(Project p) => AgentLine(p.Agent, p.AgentSetups.GetValueOrDefault(AgentOf(p).Id) ?? new AgentSetup());

    private static string AgentLine(string? agent, AgentSetup setup)
        => $"{Agents.Of(agent).Name}, model: {setup.Model ?? "its default"}, effort: {setup.Effort ?? "its default"}";

    /// <summary>What pressing the project dialog's Next, Open, Clone, Save or Suggest features amounts to, as commands.</summary>
    public void EchoProjectForm()
    {
        if (PForm is not { } f) return;
        static string Q(string s) => s.Contains(' ') ? """ + s + """ : s;
        var name = f.Name.Trim();
        var remote = f.Remote.Trim();
        if (f.Step == "describe") { Add("cmd", (f.Mode == "plan" ? "/project plan " : "/project describe ") + f.Description.Trim().ReplaceLineEndings(" ")); return; }
        switch (f.Mode)
        {
            case "new": Add("cmd", $"/project new {name} in {f.Location.Trim()}"); break;
            case "open": Add("cmd", "/project open " + f.Folder.Trim().Trim('"')); break;
            case "clone": Add("cmd", $"/project clone {remote} {Q(f.Folder.Trim().Trim('"'))}"); break;
            case "settings" when Proj(f.ProjectId) is { } p:
                if (name.Length > 0 && name != p.Name) Add("cmd", "/project rename " + name);
                if ((p.Remote ?? "") != remote) Add("cmd", "/project remote " + (remote.Length > 0 ? remote : "none"));
                if (f.Agent != AgentOf(p).Id) Add("cmd", "/project agent " + f.Agent);
                var was = p.AgentSetups.GetValueOrDefault(f.Agent) ?? new AgentSetup();
                if (f.Setup.Model != was.Model) Add("cmd", "/project model " + (f.Setup.Model ?? "default"));
                if (f.Setup.Effort != was.Effort) Add("cmd", "/project effort " + (f.Setup.Effort ?? "default"));
                var commands = f.Commands.Split('\n').Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();
                foreach (var c in commands.Where(c => !p.Commands.Contains(c))) Add("cmd", "/project allow " + c);
                foreach (var c in p.Commands.Where(c => !commands.Contains(c))) Add("cmd", "/project deny " + c);
                foreach (var (verb, text, had) in new[] { ("copy", f.Copies, p.Copies), ("prepare", f.Prepare, p.Prepare), ("check", f.Checks, p.Checks) })
                {
                    var lines = CommandCatalog.Lines(text).Distinct().ToList();
                    foreach (var c in lines.Except(had)) Add("cmd", $"/project {verb} {c}");
                    foreach (var c in had.Except(lines)) Add("cmd", $"/project {verb} not {c}");
                }
                break;
        }
    }

    private static string FormStatus(ProjectForm f) => f.Step switch
    {
        "describe" => $"Setting up {f.Folder}: /project describe <text>, or /project create bare.",
        "review" => PlanList(f),
        _ => $"The {f.Mode} project dialog is open: /project cancel closes it.",
    };

    private static string PlanList(ProjectForm f)
        => "Proposed features ([x] kept):\n"
           + string.Join("\n", PlanLines(f))
           + "\n/project keep|drop <feature>, /project move <feature> under|before|after <feature>, /project suggest, then /project create" + (f.Mode == "plan" ? "." : " (or /project create bare).");

    private static IEnumerable<string> PlanLines(ProjectForm f)
    {
        var files = f.Owners().Values.CountBy(x => x).ToDictionary(x => x.Key, x => x.Value);
        return f.Plan.Select(x => $"  [{(x.Exists ? "=" : x.Keep ? "x" : " ")}] {x.Path}  {x.Purpose}" + (files.TryGetValue(x.Path, out var n) ? $" ({Plural(n, "file")})" : "") + (x.Exists ? " (there already)" : ""));
    }

    // ---------- features ----------

    internal Task CmdFeature(string args)
    {
        var (verb, rest) = Word(args);
        if (U.Project is not { } pid) { Err("Pick a project first: /cd <project>:"); return Done; }
        var n = Here;
        switch (verb)
        {
            case "":
                if (n is null) { Err("No feature is picked: /cd <feature>"); return Done; }
                var purpose = Proj(pid)?.Purposes.GetValueOrDefault(n.Feature);
                Out($"/{n.Feature}" + (purpose is { Length: > 0 } ? $"\n{purpose}" : "")
                    + (Proj(pid) is { } in_ && !n.IsTrunk ? $"\n{RoleLine(in_, n.Feature)}" + (in_.Roles.GetValueOrDefault(n.Feature)?.Notes.Count is > 0 and var many ? $"\n{Plural(many, "note")} (/feature note)" : "") : "")
                    + $"\n{Plural(Kids(n.Id).Count(), "sub-feature")}, {Plural(D.Tasks.Count(t => t.Node == n.Id), "task")}"
                    + (Proj(pid) is { } its && CheckText(its, n.Feature) is { } check ? "\n" + check : ""));
                return Done;
            case "new":
                if (rest.Length == 0) { Err("/feature new <name>"); return Done; }
                if (FeatureNameProblem(rest) is { } bad) { Err(bad); return Done; }
                NewFeature((n ?? RootOf(pid))?.Id, rest);
                return Done;
            case "rename":
                if (n is not { Parent: not null }) { Err(n is null ? "Pick a feature first: /cd <feature>" : $"/{n.Feature} holds the releases: it can't be renamed."); return Done; }
                if (rest.Length == 0) { Err("/feature rename <name>"); return Done; }
                if (FeatureNameProblem(rest) is { } bad2) { Err(bad2); return Done; }
                RenameFeature(n.Id, rest);
                return Done;
            case "delete":
                if (n is not { Parent: not null }) { Err(n is null ? "Pick a feature first: /cd <feature>" : $"/{n.Feature} holds the releases: it can't be deleted."); return Done; }
                AskDeleteNode(n);
                SayAnswer();
                return Done;
            case "move":
            {
                if (n is not { Parent: { } above }) { Err(n is null ? "Pick a feature first: /cd <feature>" : $"/{n.Feature} holds the releases: it stays at the top."); return Done; }
                var (where, other) = Word(rest);
                var beside = where is "before" or "after" ? ResolveFeature(pid, Node(above), other, out _) : null;
                if (where is not ("up" or "down" or "first" or "last" or "before" or "after") || where is "before" or "after" && beside is null)
                { Err("/feature move <up | down | first | last | before <feature> | after <feature>>, among the features beside it"); return Done; }
                if (beside is not null && beside.Parent != above) { Err($"/{beside.Feature} is in another feature. This changes the order only: a feature that is made stays under its parent."); return Done; }
                if (!MoveFeature(n.Id, where, beside?.Id)) { Out($"/{n.Feature} is there already."); return Done; }
                Out("In this order: " + string.Join(", ", Kids(above).Select(k => k.Name)));
                return Done;
            }
            case "role" or "agent" or "model" or "effort" or "purpose" or "note" or "notes":
                CmdRole(verb, rest);
                return Done;
            default:
                Err("/feature [new <name> | rename <name> | move <up | down | first | last | before <feature> | after <feature>> | role | agent <name> | model <name> | effort <level> | purpose <text> | note [not] <text> | delete]");
                return Done;
        }
    }

    /// <summary>/assign: which files belong to the picked feature; with a file or folder and a feature, gives it to that one.</summary>
    internal Task CmdAssign(string args)
    {
        if (U.Project is not { } pid || Sol(pid) is not { } s) { Err("Pick a project first: /cd <project>:"); return Done; }
        var words = PlainCommand.Split(args);
        if (words.Count == 0)
        {
            if (Here is not { } n) { Err("Pick a feature first: /cd <feature>"); return Done; }
            var files = FilesUnder(n);
            Out(files.Count == 0 ? (n.IsTrunk ? "Every file belongs to a feature." : $"No files belong to /{n.Feature}. /assign <file or folder/> <feature> gives it some.")
                : (n.IsTrunk ? $"{Plural(files.Count, "file belongs", "files belong")} to no feature:\n" : $"{Plural(files.Count, "file belongs", "files belong")} to /{n.Feature}:\n")
                  + string.Join("\n", files.Take(60).Select(f => "  " + f.Path + (f.Feature != n.Feature ? $"   /{f.Feature}" : ""))) + (files.Count > 60 ? $"\n  and {files.Count - 60} more" : ""));
            return Done;
        }
        if (words.Count == 1 && U.File is not null && Task(U.Task) is null) words.Insert(0, U.File);
        if (words.Count != 2) { Err("/assign <file or folder/> <feature | none>"); return Done; }
        var to = words[1].Equals("none", StringComparison.OrdinalIgnoreCase) ? s.Trunk : ResolveFeature(pid, null, words[1], out var error)?.Feature;
        if (to is null) { Err($"There is no feature “{words[1]}”."); return Done; }
        Problem = null;
        if (!Assign(pid, words[0], to)) { Err(Problem?.Text ?? "It can't go there."); return Done; }
        Out(s.IsTrunk(to) ? $"{words[0]} belongs to no feature now." : $"{words[0]} belongs to /{to} now. Only the label changed: the code stays where it is.");
        return Done;
    }

    /// <summary>/tick and /untick: the feature named (or the picked one), with every feature under it; /untick all clears them.</summary>
    internal Task CmdTick(string args, bool tick)
    {
        if (U.Project is not { } pid) { Err("Pick a project first."); return Done; }
        var a = args.Trim();
        if (!tick && a.Equals("all", StringComparison.OrdinalIgnoreCase)) ClearChecks();
        else
        {
            FeatureNode? n;
            if (a.Length == 0) n = Here;
            else n = ResolveFeature(pid, Here, a, out var error) ?? Fail2(error);
            if (n is null) { if (a.Length == 0) Err("Pick a feature first, or name one: /tick /Banner"); return Done; }
            var all = Subtree(n.Id).All(U.Checked.Contains);
            if (all == tick) { Out($"/{n.Feature} is {(tick ? "ticked" : "not ticked")} already."); return Done; }
            ToggleCheck(n.Id);
        }
        var (picked, uses) = Selection(pid);
        Out(picked.Count == 0 ? "Nothing is ticked." : "Ticked: " + string.Join(", ", picked.Select(f => "/" + f))
            + (uses.Count > 0 ? "\nThey build on (published and released with them): " + string.Join(", ", uses.Select(f => "/" + f)) : ""));
        return Done;
    }

    private FeatureNode? Fail2(string error)
    {
        Err(error);
        return null;
    }

    // ---------- the period ----------

    internal Task CmdPeriod(string args)
    {
        if (U.Project is not { } pid || SpanOf(pid) is not { } span) { Err("Pick a project with some work in it first."); return Done; }
        var a = args.Trim();
        if (a.Length == 0)
        {
            var (from, to) = PeriodDays(span);
            Out(!Filtering ? "All time. /period <from>..<to>, /period 7d or /period today narrows it."
                : $"{FormatDay(DayStart(span.Start, from))} – {FormatDay(DayStart(span.Start, to))}. /period all shows every day.");
            return Done;
        }
        if (a.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            ClearPeriod();
            Out("All time.");
            return Done;
        }
        long first, last;
        var today = DayStart(Now);
        if (a.Length > 1 && a.EndsWith('d') && int.TryParse(a[..^1], out var days) && days > 0)
        {
            first = DayStart(today, -(days - 1));
            last = today;
        }
        else
        {
            var range = a.Split(["..", " to "], 2, StringSplitOptions.TrimEntries);
            if (ParseDay(range[0]) is not { } f) { Err($"“{range[0]}” isn't a day: try today, yesterday, 18 Dec or 2026-12-18."); return Done; }
            long? l = range.Length > 1 ? ParseDay(range[1]) : f;
            if (l is null) { Err($"“{range[1]}” isn't a day: try today, yesterday, 18 Dec or 2026-12-18."); return Done; }
            (first, last) = f <= l ? (f, l.Value) : (l.Value, f);
        }
        U.Range[pid] = [first <= span.Start ? null : first, last >= today ? null : DayStart(last, 1) - 1];
        Commit();
        Out($"{FormatDay(first)} – {FormatDay(last)}" + (Filtering ? "" : " (that's all of it)"));
        return Done;
    }

    /// <summary>The start of the day named: today, yesterday, 2026-12-18, 18 Dec, Dec 18 (this year, or last year when that's ahead).</summary>
    public static long? ParseDay(string text)
    {
        var t = text.Trim();
        if (t.Equals("today", StringComparison.OrdinalIgnoreCase)) return DayStart(Now);
        if (t.Equals("yesterday", StringComparison.OrdinalIgnoreCase)) return DayStart(Now, -1);
        string[] withYear = ["yyyy-MM-dd", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy"], noYear = ["d MMM", "d MMMM", "MMM d", "MMMM d"];
        foreach (var culture in new[] { CultureInfo.CurrentCulture, CultureInfo.InvariantCulture })
        {
            if (DateTime.TryParseExact(t, withYear, culture, DateTimeStyles.AllowWhiteSpaces, out var d)) return Start(d);
            if (DateTime.TryParseExact(t, noYear, culture, DateTimeStyles.AllowWhiteSpaces, out d))
            {
                var now = Local(Now);
                d = new DateTime(now.Year, d.Month, d.Day);
                if (d.Date > now.Date) d = d.AddYears(-1);
                return Start(d);
            }
        }
        return null;
        static long Start(DateTime d) => new DateTimeOffset(d.Date, TimeZoneInfo.Local.GetUtcOffset(d.Date)).ToUnixTimeMilliseconds();
    }

    /// <summary>What dragging the period's slider amounts to, as a command: "/period 18 Dec..19 Dec", or "/period all".</summary>
    public string PeriodCommand()
    {
        if (!Filtering || SpanOf(U.Project) is not { } span) return "/period all";
        var (from, to) = PeriodDays(span);
        return $"/period {FormatDay(DayStart(span.Start, from))}..{FormatDay(DayStart(span.Start, to))}";
    }

    /// <summary>Shows a command a click ran, replacing the last line when that was the same command (a slider being dragged).</summary>
    public void EchoReplacing(string command)
    {
        var name = command.Split(' ')[0];
        if (_shell.Count > 0 && _shell[^1] is { Who: "cmd" } last && last.At == Place && last.Text.Split(' ')[0] == name) last.Text = command;
        else Add("cmd", command);
        Changed?.Invoke();
    }

    // ---------- files, versions and the diff ----------

    internal Task CmdFiles(string args)
    {
        var a = args.Trim().ToLowerInvariant();
        if (a is not ("list" or "tree")) { Out($"Files shown as a {U.FilesView}: /files list or /files tree."); return Done; }
        SetFilesView(a);
        return Done;
    }

    internal Task CmdDiscard(string args)
    {
        if (Proj(U.Project) is not { } p) { Err("Pick a project first."); return Done; }
        if (Task(U.Task) is { } t && TaskSubtree(t.Id).Select(Task).OfType<WorkTask>().Any(x => x.Own && (HasEdits(x) || IsBusy(x))))
        {
            if (TaskSubtree(t.Id).Select(Task).OfType<WorkTask>().Any(IsBusy)) { Err("The agent is working on this task. /stop it first."); return Done; }
            AskDiscardEdits(t);
            SayAnswer();
            return Done;
        }
        if (IsRunningIn(p.Id)) { Err("An agent is working in the solution folder. /stop it first."); return Done; }
        if (InUse(p.Id) is { } use) { Err(use); return Done; }
        if (Sol(p.Id) is not { IsDirty: true }) { Out("There are no edits waiting to be recorded here."); return Done; }
        AskDiscardEdits(p.Id);
        SayAnswer();
        return Done;
    }

    /// <summary>The picked file's versions, newest first, as /log lists them; remembered for /version and /compare.</summary>
    private HistoryView? Versions(out string? error)
    {
        error = null;
        if (U.File is null) { error = "Pick a file first: /log lists the task's files, /diff <file> picks one."; return null; }
        if (History() is not { } h || h.Shown.Count == 0) { error = $"{U.File} has no versions yet."; return null; }
        _listedVersions = h.Shown.Select(v => v.Id).ToList();
        return h;
    }

    internal Task CmdVersion(string args)
    {
        var (n, rest) = Word(args);
        if (Versions(out var error) is not { } h) { Err(error!); return Done; }
        if (n.Length == 0) { Out(VersionList(h)); return Done; }
        if (!int.TryParse(n, out var i) || i < 1 || i > h.Shown.Count) { Err($"/version <1–{h.Shown.Count}> [open]. " + VersionList(h)); return Done; }
        var v = h.Shown[i - 1];
        if (rest.Equals("open", StringComparison.OrdinalIgnoreCase))
        {
            if (v.Task is null) { Err("That version wasn't made by a task here."); return Done; }
            OpenVersion(v.Id);
        }
        else SelectVersion(v.Id);
        return Done;
    }

    private string VersionList(HistoryView h)
        => (U.File ?? "") + "\n" + string.Join("\n", h.Shown.Select((v, i) => $"{(i == h.Selected ? "›" : " ")}{i + 1,3} {v.Act} {NameOf(v)}  ·  {DetailOf(v)}"));

    internal Task CmdCompare(string args)
    {
        var a = args.Trim().ToLowerInvariant();
        if (Versions(out var error) is not { } h) { Err(error!); return Done; }
        if (a is "" or "before") { SetCompare(null); return Done; }
        if (!int.TryParse(a, out var i) || i < 1 || i > h.Shown.Count) { Err($"/compare before, or /compare <1–{h.Shown.Count}>. " + VersionList(h)); return Done; }
        if (i - 1 == h.Selected) { Err("That's the version being shown: compare it with another one."); return Done; }
        SetCompare(h.Shown[i - 1].Id);
        return Done;
    }

    internal Task CmdDiffView(string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "inline": SetInlineDiff(true); break;
            case "side": SetInlineDiff(false); break;
            case "whole": SetWholeFile(true); break;
            case "changes": SetWholeFile(false); break;
            default:
                Out($"The diff is {(U.InlineDiff ? "inline" : "side by side")}, showing {(U.WholeFile ? "the whole file" : "the changes")}: /diffview inline | side | whole | changes");
                break;
        }
        return Done;
    }

    // ---------- answers, problems and blades ----------

    internal Task CmdAnswer(bool yes)
    {
        if (Confirm is null) { Err("Nothing is waiting for an answer."); return Done; }
        Answer(yes);
        return Done;
    }

    internal Task CmdProblem(string args)
    {
        if (Problem is not { } p) { Out("No problem is showing."); return Done; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                Out(p.Text + (p.ActionLabel is { } l ? $"\n/problem fix: {l} · /problem dismiss" : "\n/problem dismiss"));
                break;
            case "fix" when p.Action is not null: SolveProblem(); break;
            case "fix": Err("This one has nothing to do: /problem dismiss."); break;
            case "dismiss": DismissProblem(); break;
            default: Err("/problem [fix | dismiss]"); break;
        }
        return Done;
    }

    private static Blade? BladeNamed(string name)
    {
        var a = name.Trim();
        if (a.Length == 0) return null;
        // What were the Context blade and its file are now the right side of Changes.
        if (a.Equals("context", StringComparison.OrdinalIgnoreCase) || a.Equals("file", StringComparison.OrdinalIgnoreCase) || a.Equals("files", StringComparison.OrdinalIgnoreCase))
            return Blade.Changes;
        var all = Enum.GetValues<Blade>();
        // Exactly named first, so "ch" or "c" doesn't pick Chat over Changes by accident of order.
        return all.Where(b => b.ToString().Equals(a, StringComparison.OrdinalIgnoreCase)).Cast<Blade?>().FirstOrDefault()
               ?? all.Where(b => b.ToString().StartsWith(a, StringComparison.OrdinalIgnoreCase)).Cast<Blade?>().FirstOrDefault();
    }

    /// <summary>/close &lt;blade&gt;: what its × does, which unpicks what opened it.</summary>
    internal Task CmdClose(string args)
    {
        // The file, not the blade: the right side of Changes empties and its file column stays.
        if (args.Trim().ToLowerInvariant() is "file" or "context")
        {
            if (U.File is null) Err("No file is open.");
            else SelectFile(null);
            return Done;
        }
        switch (BladeNamed(args))
        {
            case Blade.Features: SelectProject(null); break;
            case Blade.Tasks: SelectNode(null); break;
            case Blade.Changes: SelectTask(null); break;
            case Blade.Projects: Err("Projects can't be closed: /fold projects folds it to a strip."); break;
            case Blade.Chat: Err("The chat can't be closed: /fold chat folds it to a strip."); break;
            default: Err("/close features, tasks, changes or file"); break;
        }
        return Done;
    }

    internal Task CmdFold(string args, bool fold)
    {
        // The file column of Changes folds too, to give the diff the width.
        if (args.Trim().Equals("files", StringComparison.OrdinalIgnoreCase)) { SetCollapsed("Files", fold); return Done; }
        // And the chat under the tasks, down to its heading.
        if (args.Trim().ToLowerInvariant() is "task-chat" or "taskchat") { SetCollapsed(TaskChat, fold); return Done; }
        if (BladeNamed(args) is not { } b) { Err($"/{(fold ? "fold" : "unfold")} chat, projects, features, tasks, changes, files or task-chat"); return Done; }
        SetCollapsed(b.ToString(), fold);
        return Done;
    }

    /// <summary>/chat: how much of the window the Chat blade takes.</summary>
    internal Task CmdTheme(string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "light": SetTheme("light"); break;
            case "dark": SetTheme("dark"); break;
            case "system": SetTheme(null); break;
            case "": Out(U.Theme is { } theme ? $"The colours are {theme}. /theme system follows your system's." : $"The colours follow your system's, {(ShowsDark ? "dark" : "light")} now. /theme light or /theme dark keeps to one."); break;
            default: Err("/theme light, dark or system"); break;
        }
        return Done;
    }

    internal Task CmdChat(string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "full": SetChatFull(true); break;
            case "partial": SetChatFull(false); break;
            case "strip": SetCollapsed("Chat", true); break;
            default: Err("/chat full, partial or strip"); break;
        }
        return Done;
    }
}
