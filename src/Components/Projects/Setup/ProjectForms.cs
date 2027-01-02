using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Checks;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Projects;

/// <summary>The project dialog: a new folder, one that is there, one to clone, or a project's settings; then its first features.</summary>
[Part]
public sealed class ProjectForms(AppData data, Activity activity, Notices notices, Solutions solutions, Tree tree, TaskBook book, Workers workers, FeatureMap map,
    Navigation go, Removing removing, CheckQueue checks, Hooks hooks, LocalServer server, CommandFinder finder)
{
    public ProjectForm? PForm { get; set { field = value; (activity.InDialog, activity.Shaped) = (value is not null, value?.ProjectId); } }

    // ---------- removing ----------

    /// <summary>Takes the project off the list. Its folder and repository stay as they are.</summary>
    public void AskRemoveProject()
    {
        if (solutions.Proj(data.U.Project) is not { } p) return;
        if (workers.AtWork(p.Id) is { } busy) { notices.Fail(busy); return; }
        var nt = data.D.Tasks.Count(t => t.Project == p.Id);
        var edited = data.D.Tasks.Count(t => t.Project == p.Id && t.Own && book.HasEdits(t));
        notices.Ask("Remove project", $"{p.Name} and its {Plural(nt, "task")} will be removed from the workspace. The folder {p.Folder} and its ChangeGraph repository stay as they are."
            + (edited > 0 ? $" {Plural(edited, "task has", "tasks have")} edits not recorded yet in {(edited == 1 ? "its own folder: they go with it" : "their own folders: they go with them")}, and that can't be undone." : ""), () =>
        {
            if (workers.AtWork(p.Id) is { } now) { notices.Fail(now); return; }
            removing.RemoveTasks(data.D.Tasks.Where(t => t.Project == p.Id).Select(t => t.Id).ToList());
            data.D.Projects.Remove(p);
            data.U.Range.Remove(p.Id);
            solutions.Closed(p.Id);
            foreach (var x in hooks.Of<IFollowsProjects>()) x.Removed(p);
            go.SelectProject(data.D.Projects.FirstOrDefault()?.Id);
        }, "Remove");
    }

    // ---------- projects ----------

    public void BeginProjectForm(string mode)
    {
        go.Edit = null;
        var p = mode is "settings" or "plan" ? solutions.Proj(data.U.Project) : null;
        var s = mode == "plan" ? solutions.Sol(p?.Id) : null;
        if (mode == "plan" && (p is null || s is null)) { notices.Fail(p is null ? "Pick a project first." : solutions.ProjectProblem(p.Id) ?? "The project can't be opened."); return; }
        if (mode == "plan" && !Ways.Of(p).HasFeatures) { notices.Fail(Ways.NoFeatures); return; }
        PForm = new ProjectForm
        {
            Mode = mode,
            ProjectId = p?.Id,
            Name = p?.Name ?? "",
            Folder = p?.Folder ?? "",
            Remote = p?.Remote ?? "",
            Commands = string.Join('\n', p?.Commands ?? []),
            Copies = string.Join('\n', p?.Copies ?? []),
            Prepare = string.Join('\n', p?.Prepare ?? []),
            Checks = string.Join('\n', p?.Checks ?? []),
            Location = mode == "new" ? DefaultLocation() : "",
            Agent = AgentCatalog.Of(p?.Agent).Id,
            Setups = new(p?.AgentSetups ?? []),
            Step = mode == "plan" ? "describe" : "details",
            Way = mode switch { "new" => Ways.LikeSpaice, "open" or "clone" => null, _ => Ways.Of(p) },
            Opened = s,
            Description = s is null ? "" : p!.Purposes.GetValueOrDefault(s.Trunk, ""),
            Asked = s is not null && book.Task(data.U.Task) is { } asked && s.IsTrunk(asked.Feature) ? asked.Id : null,
        };
        if (mode == "settings" && p is not null && BuildsWith.Commands(p).Count == 0) finder.Suggest(PForm, p);
        data.Refresh();
    }

    /// <summary>Where a new project goes unless another place is chosen: beside the last project added, else the usual place for code.</summary>
    private string DefaultLocation()
    {
        if (data.D.Projects.LastOrDefault() is { } last && Path.GetDirectoryName(last.Folder.TrimEnd('\\', '/')) is { Length: > 0 } beside) return beside;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var repos = Path.Combine(home, "source", "repos");
        return Directory.Exists(repos) ? repos : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    /// <summary>The folder a new project would be made in, or null while its name or place is missing.</summary>
    public static string? NewFolder(ProjectForm f)
    {
        var name = f.Name.Trim();
        var location = f.Location.Trim().Trim('"');
        if (location.Length == 0 || !IsFolderName(name)) return null;
        try { return Path.GetFullPath(Path.Combine(location, name)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>
    /// Whether Windows takes this as one folder's name: none of \ / : * ? " &lt; &gt; | or control characters, not ending in a
    /// dot or space, and not a device name such as CON or COM1. (.NET's own list leaves some of these out.)
    /// </summary>
    public static bool IsFolderName(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ')) return false;
        if (name.Any(c => c < 32 || "\\/:*?\"<>|".Contains(c)) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL")
               && !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
    }

    /// <summary>Takes away the folder a new project's form made, if nothing has been put in it.</summary>
    private static void UnmakeFolder(ProjectForm f)
    {
        if (!f.MadeFolder) return;
        try
        {
            if (Directory.Exists(f.Folder) && !Directory.EnumerateFileSystemEntries(f.Folder).Any()) Directory.Delete(f.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        f.MadeFolder = false;
    }

    public void CancelProjectForm()
    {
        if (activity.MakesFeatures) return;   // it is done in a moment, and half a project is no use
        activity.Stop(Activity.PlanKey);
        if (PForm is { } made) UnmakeFolder(made);
        PForm = null;
        data.Refresh();
    }

    /// <summary>Fills in the folder from the folder picker, and the name from the folder when none was typed.</summary>
    public void PickedFolder(string folder)
    {
        if (PForm is null) return;
        if (PForm.Mode == "new")
        {
            PForm.Location = folder;
            data.Refresh();
            return;
        }
        PForm.Folder = folder;
        if (PForm.Name.Length == 0) PForm.Name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        if (PForm.Mode == "open") finder.Suggest(PForm, folder);
        data.Refresh();
    }

    /// <summary>The folder's box says something else.</summary>
    public void TypedFolder(ProjectForm f, string folder)
    {
        if (f.Folder == folder) return;
        f.Folder = folder;
        if (f.Mode == "open") finder.Suggest(f, folder.Trim().Trim('"'), typed: true);
    }

    /// <summary>The dialog's first page is filled in: on to describing the project, or it is saved.</summary>
    public void SaveProjectForm()
    {
        if (PForm is not { } f) return;
        if (f.Setup.Model is { } model && !AgentCatalog.IsModelName(model))
        {
            notices.Fail($"“{model}” can't be a model's name: use letters, digits and . _ - : / @ [ ], starting with a letter or digit.");
            return;
        }
        if (ChecksOf(f).Find(c => PlainCommand.Problem(c) is not null) is { } not) { notices.Fail($"“{not}” can't build or test the project: {PlainCommand.Problem(not)}"); return; }
        if (f.Agent == AgentCatalog.Local.Id && !server.Use(f.Server)) { notices.Fail(LocalServer.Problem(f.Server)); return; }
        switch (f.Mode)
        {
            case "settings": SaveSettings(f); break;
            case "new": MakeFolder(f); break;
            default: AddFolder(f); break;
        }
    }

    /// <summary>The commands agents may run, one on a line.</summary>
    private static List<string> CommandsOf(ProjectForm f) => f.Commands.Split('\n').Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();

    /// <summary>The commands the project is built and tested with, one on a line.</summary>
    private static List<string> ChecksOf(ProjectForm f) => CommandCatalog.Lines(f.Checks).Distinct().ToList();

    private void SaveSettings(ProjectForm f)
    {
        if (solutions.Proj(f.ProjectId) is not { } p) return;
        if (f.Way is { } way && way != Ways.Of(p) && CantBe(way, solutions.Sol(p.Id)) is { } not) { notices.Fail(not); return; }
        var prepare = CommandCatalog.Lines(f.Prepare).Distinct().ToList();
        if (prepare.Find(c => PlainCommand.Problem(c) is not null) is { } bad) { notices.Fail($"“{bad}” can't be run in new task folders: {PlainCommand.Problem(bad)}"); return; }
        p.Commands = CommandsOf(f);
        checks.SetChecks(p, ChecksOf(f));
        p.Copies = CommandCatalog.Lines(f.Copies).Distinct().ToList();
        p.Prepare = prepare;
        p.Way = f.Way?.Id;
        UseAgent(p, f);
        if (f.Name.Trim() is { Length: > 0 } name) p.Name = name;
        var remote = f.Remote.Trim();
        if ((p.Remote ?? "") != remote)
        {
            try { solutions.Sol(p.Id)?.SetRemote(remote); }
            catch (CgException ex) { notices.Fail(ex.Message); return; }
            p.Remote = remote.Length > 0 ? remote : null;
        }
        PForm = null;
        data.Commit();
    }

    /// <summary>Whether a folder is a project's already; says so.</summary>
    private bool IsThere(string folder)
    {
        if (!data.D.Projects.Any(p => string.Equals(Path.GetFullPath(p.Folder), folder, StringComparison.OrdinalIgnoreCase))) return false;
        notices.Fail($"{folder} is already in the workspace.");
        return true;
    }

    /// <summary>Makes a new project's folder, and goes on to describing it, so that the agent can plan its first features (or that is skipped).</summary>
    private void MakeFolder(ProjectForm f)
    {
        var name = f.Name.Trim();
        if (name.Length == 0) { notices.Fail("Name the project: its folder is named after it."); return; }
        if (!IsFolderName(name))
        {
            notices.Fail($"\"{name}\" can't be a folder's name: leave out \\ / : * ? \" < > |, don't end it with a dot or space, and don't use a device name such as CON or NUL.");
            return;
        }
        if (f.Location.Trim().Length == 0) { notices.Fail("Choose where to make the project's folder."); return; }
        if (NewFolder(f) is not { } made) { notices.Fail($"{f.Location.Trim()} isn't a folder path."); return; }
        if (IsThere(made)) return;
        if (Directory.Exists(made) && Directory.EnumerateFileSystemEntries(made).Any())
        {
            notices.Fail($"{made} is already there, with files in it. Choose another name or place, or use Open to add that folder.");
            return;
        }
        if (Solution.InsideOf(made) is { } outer)
        {
            notices.Fail($"{made} would be inside the git repository {outer}, and a project needs one of its own. Choose another place, or use Open to add that folder.");
            return;
        }
        try
        {
            if (!Directory.Exists(made))
            {
                Directory.CreateDirectory(made);
                f.MadeFolder = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notices.Fail($"{made} couldn't be made: {ex.Message}");
            return;
        }
        Describe(f, made, name, f.Opened);
    }

    /// <summary>Adds a folder that is there, or a clone.</summary>
    private void AddFolder(ProjectForm f)
    {
        var folder = f.Folder.Trim().Trim('"');
        if (folder.Length == 0) { notices.Fail("Choose the solution's folder."); return; }
        folder = Path.GetFullPath(folder);
        if (IsThere(folder)) return;
        var name = f.Name.Trim() is { Length: > 0 } typed ? typed : Path.GetFileName(folder.TrimEnd('\\', '/'));
        if (f.Mode == "clone") Clone(f, folder, name);
        else OpenFolder(f, folder, name);
    }

    private void Clone(ProjectForm f, string folder, string name)
    {
        var remote = f.Remote.Trim();
        if (remote.Length == 0) { notices.Fail("Give the GitHub repository's address to clone."); return; }
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            notices.Fail($"{folder} isn't empty. Clone into a new or empty folder.");
            return;
        }
        notices.Busy = $"Cloning {remote}…";
        data.Commit();
        notices.Background(() => Solution.Clone(remote, folder), s =>
        {
            notices.Busy = null;
            // Closed meanwhile: how to work on it is still the user's to say.
            PForm ??= f;
            if (PForm == f) AskWay(f, folder, name, s);
            else AddProject(name, folder, remote, CommandsOf(f), s, f);
        });
    }

    private void OpenFolder(ProjectForm f, string folder, string name)
    {
        if (!Directory.Exists(folder)) { notices.Fail($"The folder {folder} is not there."); return; }
        if (Solution.InsideOf(folder) is { } top)
        {
            notices.Fail($"{folder} is inside the git repository {top}, and a project needs one of its own. Open that folder instead.");
            return;
        }
        if (!Solution.IsRepository(folder) && !Solution.IsStartedElsewhere(folder)) { AskWay(f, folder, name, null); return; }
        try { AskWay(f, folder, name, Solution.IsRepository(folder) ? Solution.Open(folder) : Solution.Init(folder)); }
        catch (Exception ex) when (ex is CgException or IOException) { notices.Fail(ex.Message); }
    }

    /// <summary>On to how the project is to be worked on: what is there already is the user's, so they say what becomes of it.</summary>
    private void AskWay(ProjectForm f, string folder, string name, Solution? opened) => GoOn(f, "way", folder, name, opened);

    /// <summary>
    /// Goes on with how the user wants to work on the project. Without features there is nothing more to ask; a repository
    /// with features is added as it is; one with nothing in it yet is described like a new one.
    /// </summary>
    public Task ChooseWay(WayOfWork way)
    {
        if (PForm is not { Step: "way" } f || activity.MakesFeatures) return Done;
        if (CantBe(way, f.Opened) is { } not) { notices.Fail(not); return Done; }
        f.Way = way;
        if (!way.HasFeatures) return CreateProject(withPlan: false);
        if (f.Opened is { } s && s.WorkFeatures().Count > 0) AddProject(f.Name, f.Folder, f.Remote.Trim(), CommandsOf(f), s, f);
        else Describe(f, f.Folder, f.Name, f.Opened);
        return Done;
    }

    /// <summary>Why a project can't be worked on that way, or null when it can.</summary>
    public static string? CantBe(WayOfWork way, Solution? s)
        => !way.HasFeatures && s is not null && Safely(() => s.Releases().Find(x => !s.IsStart(x)), null) is { } latest
            ? $"/{s.Trunk} holds the release {latest.Name}, made of features. Work straight on it would be lost with the next release, so this project goes on with features."
            : null;

    /// <summary>On to describing the project, so that the agent can plan its first features (or that can be skipped).</summary>
    private void Describe(ProjectForm f, string folder, string name, Solution? opened) => GoOn(f, "describe", folder, name, opened);

    private void GoOn(ProjectForm f, string step, string folder, string name, Solution? opened)
    {
        f.Folder = folder;
        f.Name = name;
        f.Opened = opened;
        f.Step = step;
        notices.Problem = null;
        data.Commit();
    }

    /// <summary>Gives a project the agent, model and effort chosen in the dialog.</summary>
    private static void UseAgent(Project p, ProjectForm f)
    {
        p.Agent = f.Agent == AgentCatalog.Claude.Id ? null : f.Agent;
        p.AgentSetups = f.Setups.Where(x => x.Value != new AgentSetup()).ToDictionary(x => x.Key, x => x.Value);
    }

    public Project AddProject(string name, string folder, string remote, List<string> commands, Solution s, ProjectForm f)
    {
        var p = new Project { Id = NewId("p-"), Name = name, Folder = folder, Commands = commands, Checks = ChecksOf(f), Way = f.Way?.Id, Arranged = f.Mode == "new" ? "done" : null };
        UseAgent(p, f);
        if (remote.Length > 0)
        {
            try
            {
                s.SetRemote(remote);
                p.Remote = remote;
            }
            catch (CgException ex) { notices.Problem = new Problem(ex.Message); }
        }
        else p.Remote = s.Remote;
        solutions.Opened(p.Id, s);
        data.D.Projects.Add(p);
        tree.ForgetTree();   // read before it was there
        Safely(() => solutions.Took(p, s), false);
        PForm = null;
        notices.Busy = null;
        go.SelectProject(p.Id);
        // What was filled in and then taken out isn't wanted.
        if (f.Found.Length == 0) finder.GiveTo(p);
        return p;
    }

    /// <summary>What the main of the project being added has that its features wouldn't start with.</summary>
    public TrunkAhead? AheadOfForm => PForm?.Opened is { } s ? Safely(() => s.Ahead, null) : null;

    /// <summary>Whether there is a page before the one the dialog shows.</summary>
    public bool CanGoBack => PForm is { } f && PageBefore(f) is not null;

    /// <summary>A cloned folder has its files now, and a project that is there has its settings elsewhere: neither goes back to its details.</summary>
    private static string? PageBefore(ProjectForm f) => (f.Step, f.Mode) switch
    {
        ("review", _) => "describe",
        ("describe", "open" or "clone") => "way",
        ("describe", "new") or ("way", "open") => "details",
        _ => null,
    };

    /// <summary>Back to the page before: from the review to the description, to change it and ask again, and so on.</summary>
    public void Back()
    {
        if (activity.MakesFeatures || PForm is not { } f || PageBefore(f) is not { } before) return;
        f.Step = before;
        if (before == "details")
        {
            f.Opened = null;
            UnmakeFolder(f);
        }
        data.Refresh();
    }

    /// <summary>
    /// Creates the project: starts ChangeGraph in the folder (its files become release r0, on main), or goes on from what is
    /// there, and, when <paramref name="withPlan"/>, makes the kept features, each with its purpose and its files. For a
    /// project that is there already, only the features. In a large project that takes some seconds, so it isn't done on
    /// the window's thread; the dialog stays, and says how far it is.
    /// </summary>
    public async Task CreateProject(bool withPlan)
    {
        if (PForm is not { } f || f.Step is not ("describe" or "review") && f is not { Step: "way", Way.HasFeatures: false } || activity.PlansFeatures || activity.MakesFeatures || notices.Busy is not null) return;
        if (f.ProjectId is { } id && workers.InUse(id) is { } use) { notices.Fail(use); return; }
        var commands = CommandsOf(f);
        var plan = withPlan ? f.Plan.Where(x => x.Keep).ToList() : [];
        var missing = plan.Where(x => !x.Exists).Select(x => x.Path).ToList();
        var (name, folder, remote, description) = (f.Name, f.Folder, f.Remote.Trim(), f.Description.Trim());
        var ui = SynchronizationContext.Current;
        void Now(string what) => Post(ui, () => { if (activity.MakesFeatures) { notices.Busy = what; data.CommitSoon(); } });
        activity.MakesFeatures = true;
        notices.Busy = f.Opened is null ? "Starting ChangeGraph in the folder…" : "Making the features…";
        notices.Problem = null;
        data.Commit();
        Solution s;
        string? start = null, failed = null;
        var made = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            s = await Task.Run(() =>
            {
                var s = f.Opened ?? Solution.Init(folder);
                if (f.FromMain && f.Way is not { HasFeatures: false } && s.Ahead is { CanMove: true }) start = s.StartFromTrunk();
                foreach (var path in missing)
                {
                    Now($"Making the features…  {made.Count + 1}/{missing.Count}");
                    try { s.NewFeature(path); made.Add(path); }
                    catch (CgException ex) { failed ??= $"/{path} wasn't made: {ex.Message}"; }
                }
                return s;
            });
        }
        catch (Exception ex) when (IsTrouble(ex)) { activity.MakesFeatures = false; notices.Busy = null; notices.Fail(ex.Message); return; }
        activity.MakesFeatures = false;
        notices.Busy = null;
        var isNew = f.Mode != "plan";
        var p = isNew ? AddProject(name, folder, remote, commands, s, f) : solutions.Proj(f.ProjectId)!;
        var there = plan.Where(x => x.Exists || made.Contains(x.Path)).ToList();
        foreach (var x in there)
        {
            if (x.Purpose.Length > 0) p.Purposes[x.Path] = x.Purpose;
            if (x.Files.Count > 0) p.Files[x.Path] = x.Files;
            var uses = x.Uses.Where(u => there.Exists(y => y.Path == u)).ToList();
            if (uses.Count > 0) p.Links[x.Path] = p.Links.GetValueOrDefault(x.Path, []).Union(uses).ToList();
        }
        if (there.Count > 0) p.Order = there.Select(x => x.Path).Concat(p.Order).Distinct().ToList();
        if (description.Length > 0) p.Purposes[s.Trunk] = description;
        map.ForgetOwners(p);
        tree.ForgetTree();
        PForm = null;
        // Work goes on where the user left off.
        if (!Ways.Of(p).HasFeatures && tree.Node(Tree.NodeId(p.Id, Safely(() => s.Head, ""))) is { } on) go.SelectNode(on.Id);
        if (failed is not null) notices.Problem = new Problem(failed);
        else if (made.Count > 0)
            notices.Problem = new Problem((isNew ? $"Created the project with {Plural(made.Count, "feature")}." : $"Added {Plural(made.Count, "feature")}.")
                                  + (start is null ? "" : $" They start from /{s.Trunk} as it is now ({start})."), Good: true);
        data.Commit();
        if (p.Files.Count == 0) return;
        if (f.Code is { } code && code.Files.Count == Safely(s.StartFiles, []).Count) map.KeepCode(p, s, code);
        _ = map.FindLinks(p, s);
    }
}
