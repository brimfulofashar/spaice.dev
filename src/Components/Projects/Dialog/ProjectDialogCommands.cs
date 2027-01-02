using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Projects;

/// <summary>What /project does in the project dialog: adding a project, describing it, and planning its features.</summary>
[Part]
public sealed class ProjectDialogCommands(AppData data, Notices notices, Solutions solutions, CommandLog log, ProjectForms forms, Mapping mapping)
{
    /// <summary>What /project keep, drop and move take: the proposed features.</summary>
    public IEnumerable<string> Planned(string typed)
    {
        if (forms.PForm is not { Step: "review" } f) return ["keep ", "drop ", "move "];
        var verb = Word(typed).Verb;
        return verb is "keep" or "drop" or "move" ? f.Plan.Select(x => $"{verb} {x.Path}" + (verb == "move" ? " under " : "")) : ["keep ", "drop ", "move "];
    }

    /// <summary>Runs /project with one of the dialog's words; null when it isn't one.</summary>
    public Task? Run(string verb, string rest)
    {
        switch (verb)
        {
            case "new": New(rest); break;
            case "open": Open(rest); break;
            case "clone": Clone(rest); break;
            case "way" when forms.PForm is { Step: "way" }: return Way(rest);
            case "plan": return Plan(rest);
            case "describe": return Describe(rest);
            case "suggest": return Suggest();
            case "keep" or "drop": Keep(rest, verb == "keep"); break;
            case "move": Move(rest); break;
            case "create": return Create(rest);
            case "back": Back(); break;
            case "cancel":
                if (forms.PForm is null) log.Err("No project dialog is open.");
                else forms.CancelProjectForm();
                break;
            default: return null;
        }
        return Done;
    }

    /// <summary>/project way, while a project that is there is being added: goes on with it.</summary>
    private async Task Way(string rest)
    {
        if (Ways.Find(rest) is not { } way) { log.Out(WayList("How do you want to work on it?")); return; }
        await forms.ChooseWay(way);
        SayDescribe();
    }

    /// <summary>The ways to work on a project, each with what it means.</summary>
    /// <param name="now">The one it has, if it has one.</param>
    public static string WayList(string title, WayOfWork? now = null)
        => title + "\n" + string.Join("\n", Ways.All.Select(x => $"  {(x == now ? "(•) " : "")}{x.Id}: {x.Name}. {x.About}")) + $"\n/project way <{string.Join(" | ", Ways.All.Select(x => x.Id))}>";

    /// <summary>What to do next, once a folder is ready to be described.</summary>
    private void SayDescribe()
    {
        if (forms.PForm is { Step: "describe" } now)
            log.Out((now.Opened is null ? "ChangeGraph hasn't started in it yet. " : "It has no features yet. ") + "Describe it: /project describe <what it is and does>, or /project create bare."
                + (forms.AheadOfForm is { CanMove: true } newer ? $"\n{FeatureMap.AheadText(newer, now.Opened!.Trunk)} They will, unless you say /project start {newer.Start}." : ""));
    }

    private void New(string rest)
    {
        forms.BeginProjectForm("new");
        if (rest.Length == 0) { log.Out("Name it in the dialog, or: /project new <name> [in <folder>]"); return; }
        var at = rest.LastIndexOf(" in ", StringComparison.OrdinalIgnoreCase);
        forms.PForm!.Name = at < 0 ? rest : rest[..at].Trim();
        if (at >= 0) forms.PForm.Location = Unquote(rest[(at + 4)..]);
        data.Refresh();   // the dialog's boxes show them first, as if typed: a box going away keeps what it shows
        forms.SaveProjectForm();
        if (forms.PForm is { Step: "describe" } made) log.Out($"Made {made.Folder}. Describe it: /project describe <what it is and does>, or /project create bare.");
    }

    private void Open(string rest)
    {
        forms.BeginProjectForm("open");
        if (rest.Length == 0) { log.Out("Choose the folder in the dialog, or: /project open <folder>"); return; }
        forms.PickedFolder(Unquote(rest));
        forms.SaveProjectForm();
        if (forms.PForm is { Step: "way" } now) log.Out(WayList($"{now.Name} is there already. How do you want to work on it?"));
    }

    private void Clone(string rest)
    {
        var parts = PlainCommand.Split(rest);
        forms.BeginProjectForm("clone");
        if (parts.Count == 0) { log.Out("Fill in the dialog, or: /project clone <url> <folder>"); return; }
        forms.PForm!.Remote = parts[0];
        if (parts.Count == 1) { log.Out("Choose the folder to clone into in the dialog, or: /project clone <url> <folder>"); return; }
        forms.PForm.Folder = string.Join(" ", parts.Skip(1));
        forms.PForm.Name = Path.GetFileName(forms.PForm.Folder.TrimEnd('\\', '/'));
        data.Refresh();
        forms.SaveProjectForm();
    }

    private Task Plan(string rest)
    {
        forms.BeginProjectForm("plan");
        if (forms.PForm is not { Mode: "plan" } planning) return Done;
        if (rest.Length > 0) return Describe(rest);
        log.Out(planning.Description.Length > 0
            ? "Described as: " + OneLine(planning.Description, 300) + "\n/project suggest has features planned from that; /project describe <text> changes it."
            : "Describe it: /project describe <what it is and does>.");
        return Done;
    }

    private async Task Describe(string rest)
    {
        if (forms.PForm is null && solutions.Proj(data.U.Project) is not null && rest.Length > 0) forms.BeginProjectForm("plan");
        if (forms.PForm is not { Step: "describe" or "review" } f) { log.Err("Pick a project, or start one: /project new <name> or /project open <folder>."); return; }
        if (rest.Length == 0) { log.Err("/project describe <what the project is and what it should do>"); return; }
        f.Step = "describe";
        f.Description = rest;
        data.Refresh();
        log.Out(f.Worker.Name + " is reading the folder and planning the features…");
        data.Commit();
        await Suggest();
    }

    private async Task Suggest()
    {
        if (forms.PForm is not { Step: "describe" or "review" }) { log.Err("Describe the project first: /project describe <text>"); return; }
        await mapping.PlanFeatures();
        if (forms.PForm is { Step: "review" } planned) log.Out(PlanList(planned));
    }

    private void Keep(string rest, bool keep)
    {
        if (forms.PForm is not { Step: "review" } f) { log.Err("There are no proposed features to keep or drop."); return; }
        if (Named(f, rest) is not { } path) { log.Err($"No proposed feature “{rest}”. " + PlanList(f)); return; }
        mapping.KeepPlanned(path, keep);
        log.Out(PlanList(f));
    }

    private void Move(string rest)
    {
        if (forms.PForm is not { Step: "review" } f) { log.Err("There are no proposed features to move. For one that is there: /feature move."); return; }
        var words = PlainCommand.Split(rest);
        var how = words.Count == 3 ? words[1].ToLowerInvariant() : "";
        if (how is not ("under" or "before" or "after")) { log.Err("/project move <feature> <under | before | after> <feature | main>"); return; }
        if (Named(f, words[0]) is not { } what) { log.Err($"No proposed feature “{words[0]}”. " + PlanList(f)); return; }
        var into = Named(f, words[2]) ?? (words[2].Trim('/').ToLowerInvariant() is "main" or "" ? "main" : null);
        if (into is null) { log.Err($"No proposed feature “{words[2]}”. " + PlanList(f)); return; }
        notices.Problem = null;
        if (!mapping.MovePlanned(what, how, into)) { log.Err(notices.Problem?.Text ?? $"/{what} can't go {how} /{into}."); return; }
        log.Out(PlanList(f));
    }

    /// <summary>The proposed feature with a path, which may begin with main; null when there is none.</summary>
    private static string? Named(ProjectForm f, string path)
    {
        path = path.Trim('/');
        if (path.StartsWith("main/", StringComparison.OrdinalIgnoreCase)) path = path[5..];
        return f.Plan.Find(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase))?.Path;
    }

    private async Task Create(string rest)
    {
        if (forms.PForm is not { Step: "describe" or "review" } f) { log.Err("Start one first: /project new <name> or /project open <folder>."); return; }
        await forms.CreateProject(withPlan: f.Step == "review" && !rest.Equals("bare", StringComparison.OrdinalIgnoreCase));
    }

    private void Back()
    {
        if (forms.PForm is not { } f) log.Err("No project dialog is open.");
        else if (forms.CanGoBack) forms.Back();
        else forms.CancelProjectForm();
    }

    /// <summary>What pressing the project dialog's Next, Open, Clone, Save or Suggest features amounts to, as commands.</summary>
    public void EchoProjectForm()
    {
        if (forms.PForm is not { } f) return;
        static string Q(string s) => s.Contains(' ') ? $"\"{s}\"" : s;
        var name = f.Name.Trim();
        var remote = f.Remote.Trim();
        if (f.Step == "describe") { log.Add("cmd", (f.Mode == "plan" ? "/project plan " : "/project describe ") + f.Description.Trim().ReplaceLineEndings(" ")); return; }
        switch (f.Mode)
        {
            case "new": log.Add("cmd", $"/project new {name} in {f.Location.Trim()}"); break;
            case "open": log.Add("cmd", "/project open " + f.Folder.Trim().Trim('"')); break;
            case "clone": log.Add("cmd", $"/project clone {remote} {Q(f.Folder.Trim().Trim('"'))}"); break;
            case "settings" when solutions.Proj(f.ProjectId) is { } p:
                if (name.Length > 0 && name != p.Name) log.Add("cmd", "/project rename " + name);
                if ((p.Remote ?? "") != remote) log.Add("cmd", "/project remote " + (remote.Length > 0 ? remote : "none"));
                if (f.Way is { } way && way != Ways.Of(p)) log.Add("cmd", "/project way " + way.Id);
                if (f.Agent != Roles.AgentOf(p).Id) log.Add("cmd", "/project agent " + f.Agent);
                if (f.Agent == AgentCatalog.Local.Id && f.Server.Trim() != Lemonade.Here.Shown) log.Add("cmd", "/project server " + (LocalServer.IsUsual(f.Server) ? "usual" : f.Server.Trim()));
                var was = p.AgentSetups.GetValueOrDefault(f.Agent) ?? new AgentSetup();
                if (f.Setup.Model != was.Model) log.Add("cmd", "/project model " + (f.Setup.Model ?? "default"));
                if (f.Setup.Effort != was.Effort) log.Add("cmd", "/project effort " + (f.Setup.Effort ?? "default"));
                var commands = f.Commands.Split('\n').Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();
                foreach (var c in commands.Where(c => !p.Commands.Contains(c))) log.Add("cmd", "/project allow " + c);
                foreach (var c in p.Commands.Where(c => !commands.Contains(c))) log.Add("cmd", "/project deny " + c);
                foreach (var (verb, text, had) in new[] { ("copy", f.Copies, p.Copies), ("prepare", f.Prepare, p.Prepare), ("check", f.Checks, p.Checks) })
                {
                    var lines = CommandCatalog.Lines(text).Distinct().ToList();
                    foreach (var c in lines.Except(had)) log.Add("cmd", $"/project {verb} {c}");
                    foreach (var c in had.Except(lines)) log.Add("cmd", $"/project {verb} not {c}");
                }
                break;
        }
    }

    public static string Status(ProjectForm f) => f.Step switch
    {
        "way" => WayList($"Setting up {f.Folder}. How do you want to work on it?"),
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
}
