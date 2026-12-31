using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>The blades, left to right. Each is in the context of the one to its left.</summary>
/// <summary>The blades, left to right; Alt+1 to Alt+5 in this order. The chat is pinned at the left, outside the scrolling row.</summary>
public enum Blade { Chat, Projects, Features, Tasks, Changes }

/// <summary>An inline name being typed: a renamed project, a new or renamed feature, or a new or renamed task.</summary>
public sealed record InlineEdit(char Kind, bool IsNew, string? Id = null, string? Parent = null);

/// <summary>The form of the Projects blade: open a solution folder, clone one from GitHub, or change a project's settings.</summary>
public sealed class ProjectForm
{
    /// <summary>"new" (a new folder), "open" (a folder that's there), "clone", "settings", or "plan" (features for a project that's there).</summary>
    public string Mode { get; init; } = "open";
    /// <summary>For a new project: the folder its own folder, named after it, is made in.</summary>
    public string Location { get; set; } = "";
    /// <summary>Whether this form made the project's folder (a new project), so going back or cancelling can take it away.</summary>
    public bool MadeFolder { get; set; }
    public string? ProjectId { get; init; }
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>The GitHub repository: cloned from, or shared to.</summary>
    public string Remote { get; set; } = "";
    /// <summary>Shell commands the agent may run, one per line.</summary>
    public string Commands { get; set; } = "";
    /// <summary>Files and folders git ignores that each task's folder gets a copy of, one per line.</summary>
    public string Copies { get; set; } = "";
    /// <summary>Commands run in each task's new folder, one per line.</summary>
    public string Prepare { get; set; } = "";
    /// <summary>Commands that have to pass with everything recorded in a feature, one per line.</summary>
    public string Checks { get; set; } = "";

    /// <summary>The coding agent's id.</summary>
    public string Agent { get; set; } = Agents.Claude.Id;
    /// <summary>The model and effort for each agent, by its id: picking another agent and back keeps them.</summary>
    public Dictionary<string, AgentSetup> Setups { get; init; } = [];
    /// <summary>The picked agent's model and effort.</summary>
    public AgentSetup Setup
    {
        get => Setups.GetValueOrDefault(Agent) ?? new();
        set => Setups[Agent] = value;
    }

    /// <summary>
    /// "details" (folder, name, repository, agent, commands); for a project with no features yet, or to plan more,
    /// "describe" (what the project is, to plan its features) and then "review" (the agent's proposed features).
    /// </summary>
    public string Step { get; set; } = "details";
    /// <summary>What the user says the project is, for the agent to plan its first features.</summary>
    public string Description { get; set; } = "";
    /// <summary>The features the agent proposed, in tree order.</summary>
    public List<PlannedFeature> Plan { get; set; } = [];

    /// <summary>The folder's ChangeGraph repository, when it was started there before: the project goes on from it.</summary>
    public Solution? Opened { get; set; }
    /// <summary>With main newer than where features start (see <see cref="Solution.Ahead"/>): whether they are to start from main as it is now.</summary>
    public bool FromMain { get; set; } = true;
    /// <summary>What the agent was told of the folder's code, once it was read; see <see cref="ProjectCode"/>.</summary>
    public ProjectCode? Code { get; set; }
    /// <summary>The question on main whose conversation the planning goes on from, by its task's id.</summary>
    public string? Asked { get; init; }

    /// <summary>The feature of each of the folder's files that the plan gives one, the features not kept left out.</summary>
    public Dictionary<string, string> Owners()
        => Code is null ? [] : FileOwners.Of(Code.Files, Plan.Where(x => x.Keep).Select(x => (x.Path, (IReadOnlyList<string>)x.Files)));
}

/// <summary>A feature the agent proposed: its path under main, what it's for, its files, and whether to make it.</summary>
public sealed class PlannedFeature
{
    public string Path { get; set; } = "";
    public string Purpose { get; set; } = "";
    public bool Keep { get; set; } = true;
    /// <summary>It is there already: shown to place the new ones by, and never made again.</summary>
    public bool Exists { get; init; }
    /// <summary>The files and folders there already that mainly belong to it (see <see cref="FileOwners"/>).</summary>
    public List<string> Files { get; set; } = [];
    /// <summary>The features the agent says it uses: for those with no code yet, since code says it itself.</summary>
    public List<string> Uses { get; set; } = [];
    public int Depth => Path.Count(c => c == '/');
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];
}

/// <summary>A question that needs a yes before something is done that can't be undone.</summary>
/// <param name="Verb">The yes button's word: "Delete", "Remove", "Discard" or "Create".</param>
public sealed record Confirmation(string Title, string Text, Action Yes, string Verb);

public sealed partial class WorkspaceStore
{
    public InlineEdit? Edit { get; private set; }

    public ProjectForm? PForm { get; private set; }

    public Confirmation? Confirm { get; private set; }

    /// <summary>Asks the page to scroll a blade into view.</summary>
    public event Action<Blade>? Reveal;

    public void Show(Blade blade) => Reveal?.Invoke(blade);

    // ---------- selection ----------

    public void SelectProject(string? id)
    {
        U.Project = id;
        U.Node = id is null ? null : RootOf(id)?.Id;
        U.Task = U.File = U.Version = U.Compare = null;
        Arrived();
        AfterSelect(id is null ? null : Blade.Features);
    }

    public void SelectNode(string? id)
    {
        U.Node = id;
        // A feature picked from elsewhere (a breadcrumb, "Open task") is shown: its parents are opened.
        foreach (var n in Chain(id).SkipLast(1)) U.Folded.Remove(n.Id);
        U.Task = U.File = U.Version = U.Compare = null;
        Arrived();
        AfterSelect(id is null ? null : Blade.Tasks);
    }

    /// <summary>Picks a task and, with it, the first file it changed in the period.</summary>
    public void SelectTask(string? id)
    {
        U.Task = id;
        if (Task(id) is { } picked)
            foreach (var t in TaskChain(picked).SkipLast(1)) U.TaskFolded.Remove(t.Id);
        U.File = Task(id) is { } task ? FilesOf(task).FirstOrDefault(r => r.Pending || InPeriod(r.Time))?.Path : null;
        U.Version = U.Compare = null;
        Arrived();
        AfterSelect(id is null ? null : Blade.Changes);
    }

    public void SelectFile(string? path)
    {
        U.File = path;
        U.Version = U.Compare = null;
        AfterSelect(path is null ? null : Blade.Changes);
    }

    public void SelectVersion(string? id)
    {
        U.Version = id;
        U.Compare = null;
        AfterSelect(id is null ? null : Blade.Changes);
    }

    public void SetCompare(string? id)
    {
        U.Compare = id;
        Commit();
    }

    private void AfterSelect(Blade? reveal)
    {
        Edit = null;
        Commit();
        if (reveal is { } b) Show(b);
    }

    /// <summary>Jumps to the task that made a recording, keeping its file picked.</summary>
    public void OpenVersion(string group)
    {
        if (TaskOfGroup(group) is not { } t) return;
        var nodes = Chain(t.Node).Select(n => n.Id).ToHashSet();
        U.Folded.RemoveAll(nodes.Contains);
        var tasks = TaskChain(t).Select(x => x.Id).ToHashSet();
        U.TaskFolded.RemoveAll(tasks.Contains);
        var file = U.File;
        U.Node = t.Node;
        U.Task = t.Id;
        U.File = file;
        U.Version = group;
        U.Compare = null;
        Arrived();
        AfterSelect(Blade.Changes);
    }

    // ---------- folding and view toggles ----------

    public void ToggleFold(string nodeId)
    {
        if (!U.Folded.Remove(nodeId)) U.Folded.Add(nodeId);
        Commit();
    }

    /// <summary>Opens or closes a feature's node in the tree.</summary>
    public void SetFold(string nodeId, bool open)
    {
        if (open ? U.Folded.Remove(nodeId) : AddOnce(U.Folded, nodeId)) Commit();
    }

    /// <summary>Opens or closes a task's node in the tree.</summary>
    public void SetTaskFold(string taskId, bool open)
    {
        if (open ? U.TaskFolded.Remove(taskId) : AddOnce(U.TaskFolded, taskId)) Commit();
    }

    private static bool AddOnce(List<string> list, string id)
    {
        if (list.Contains(id)) return false;
        list.Add(id);
        return true;
    }

    public void ToggleTaskFold(string taskId)
    {
        if (!U.TaskFolded.Remove(taskId)) U.TaskFolded.Add(taskId);
        Commit();
    }

    public void ToggleDir(string key, bool isOpen)
    {
        U.DirOpen[key] = !isOpen;
        Commit();
    }

    public void SetFilesView(string view)
    {
        U.FilesView = view;
        Commit();
    }

    public void SetWholeFile(bool whole)
    {
        U.WholeFile = whole;
        Commit();
    }

    /// <summary>Remembers the width the user gave a blade.</summary>
    public void SetBladeWidth(string blade, double width)
    {
        if (U.Widths.TryGetValue(blade, out var old) && Math.Abs(old - width) < 0.5) return;
        U.Widths[blade] = width;
        Commit();
    }

    /// <summary>The blades beside the chat, in the scrolling row.</summary>
    static readonly Blade[] RowBlades = [Blade.Projects, Blade.Features, Blade.Tasks, Blade.Changes];

    /// <summary>The name in <see cref="UiState.Collapsed"/> of the chat under the tasks, which folds down to its heading.</summary>
    public const string TaskChat = "TaskChat";

    public bool IsCollapsed(string blade) => U.Collapsed.Contains(blade);

    /// <summary>The blade that fills what the others leave of the window: the last one that isn't folded; null when all are.</summary>
    public Blade? FillingBlade => RowBlades.Where(b => !IsCollapsed(b.ToString())).Cast<Blade?>().LastOrDefault();

    /// <summary>Whether the chat goes across the window: it does when every blade beside it is folded to a strip.</summary>
    public bool ChatFull => FillingBlade is null && !IsCollapsed("Chat");

    /// <summary>
    /// Folds a blade to a strip (the task chat: down to its heading), or opens it again. Folding a chat that goes across
    /// the window also opens the blades it had folded, so the window isn't left empty.
    /// </summary>
    public void SetCollapsed(string blade, bool collapsed)
    {
        if (blade == "Chat" && collapsed && ChatFull) OpenRow();
        var (some, before) = (FillingBlade is not null, U.Collapsed.ToList());
        U.Collapsed.Remove(blade);
        if (collapsed) U.Collapsed.Add(blade);
        if (some && FillingBlade is null) U.CollapsedBefore = before;
        Commit();
    }

    /// <summary>
    /// Gives the chat the whole width, folding the blades beside it to strips; or puts it back beside them, opening those
    /// that were open before.
    /// </summary>
    public void SetChatFull(bool full)
    {
        U.Collapsed.Remove("Chat");
        if (!full) OpenRow();
        else if (FillingBlade is not null)
        {
            U.CollapsedBefore = U.Collapsed.ToList();
            U.Collapsed = U.Collapsed.Union(RowBlades.Select(b => b.ToString())).ToList();
        }
        Commit();
    }

    /// <summary>Whether the window shows its dark colours now, chosen or as the system has it: the window says so.</summary>
    public bool ShowsDark
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed?.Invoke();
        }
    }

    /// <summary>Gives the window its "light" or "dark" colours, or those of the system (null).</summary>
    public void SetTheme(string? theme)
    {
        U.Theme = theme;
        Commit();
    }

    /// <summary>With every blade beside the chat folded, opens those that were open before the last was folded.</summary>
    void OpenRow()
    {
        if (FillingBlade is not null) return;
        U.Collapsed.RemoveAll(c => RowBlades.Any(b => b.ToString() == c) && !U.CollapsedBefore.Contains(c));
        // Nothing remembered to open (an edited file): open them all.
        if (FillingBlade is null) U.Collapsed.RemoveAll(c => RowBlades.Any(b => b.ToString() == c));
    }

    public void SetInlineDiff(bool inline)
    {
        U.InlineDiff = inline;
        Commit();
    }

    public void SetContextShut(string key, bool shut)
    {
        if (U.ContextShut.TryGetValue(key, out var was) && was == shut) return;
        U.ContextShut[key] = shut;
        Save();
    }

    // ---------- inline names: renamed projects, new and renamed features and tasks ----------

    public void BeginEdit(InlineEdit edit)
    {
        if (edit is { Kind: 't', IsNew: true } && Task(edit.Parent) is { } above && SubTaskRefused(above, "adding a sub-task")) return;
        Edit = edit;
        PForm = null;
        if (edit is { Kind: 'n', IsNew: true, Parent: { } np }) U.Folded.Remove(np);
        if (edit is { Kind: 't', IsNew: true, Parent: { } tp }) U.TaskFolded.Remove(tp);
        Changed?.Invoke();
    }

    public void CancelEdit()
    {
        if (Edit is null) return;
        Edit = null;
        Changed?.Invoke();
    }

    /// <summary>Why the name being typed can't be used, or null. Feature names follow ChangeGraph's rule.</summary>
    public string? NameProblem(string? value) => Edit is { Kind: 'n' } ? FeatureNameProblem(value) : null;

    public void CommitEdit(string? value)
    {
        var e = Edit;
        Edit = null;
        var val = (value ?? "").Trim();
        if (e is null || val.Length == 0) { Changed?.Invoke(); return; }

        switch (e)
        {
            case { Kind: 'p' }:
                Add("cmd", "/project rename " + val);
                if (Proj(e.Id) is { } p) p.Name = val;
                break;
            case { Kind: 'n' } when FeatureNameProblem(val) is { } problem:
                Fail(problem);
                return;
            case { Kind: 'n', IsNew: true }:
                Add("cmd", "/feature new " + val);
                NewFeature(e.Parent, val);
                return;
            case { Kind: 'n' }:
                Add("cmd", "/feature rename " + val);
                RenameFeature(e.Id, val);
                return;
            case { Kind: 't', IsNew: true }:
                Add("cmd", "/task sub " + val);
                if (AddSubTask(e.Parent, val) is null) break;
                return;
            case { Kind: 't' }:
                Add("cmd", "/task rename " + val);
                if (Task(e.Id) is { } t) RenameTask(t, val);
                break;
        }
        Commit();
    }

    /// <summary>
    /// Whether a sub-task can't be opened under this task now; says why. While this task, or one above it, has edits not
    /// recorded yet (or the agent is working on it), an open sub-task would only be in the way: it couldn't take a prompt,
    /// since it would work without those edits, and the task above couldn't be done, since it has an open sub-task.
    /// </summary>
    private bool SubTaskRefused(WorkTask above, string doing)
    {
        if (IsQuestion(above)) { Fail("A question has no sub-tasks: ask on in its conversation, or pick a feature for work."); return true; }
        // Taking up a task whose own edits come back would leave a sub-task without them.
        if (TaskChain(above).Find(x => x is { Rejected: true, Kept: not null }) is { } rejected)
        {
            Fail($"“{rejected.Title}” was rejected, with edits of its own. Mark that task as not done before {doing}.", "Open that task", () => GoTo(rejected));
            return true;
        }
        if (TaskChain(above).Find(x => IsBusy(x) || HasEdits(x)) is not { } owner) return false;
        if (_running.ContainsKey(owner.Id))
        {
            Fail($"{AgentOf(owner).Name} is working on “{owner.Title}”. Wait for it to finish, then mark the task as done before {doing}.");
            return true;
        }
        if (_recording.Contains(owner.Id)) { Fail($"“{owner.Title}” is being recorded. Wait a moment for it to finish before {doing}."); return true; }
        if (_closing.Contains(owner.Id)) { Fail($"“{owner.Title}” {ClosingText(owner)}. Wait a moment for it to finish before {doing}."); return true; }
        if (!owner.Own)
        {
            var s = Sol(ProjectOf(above));
            s?.Touch();
            if (s is not { IsDirty: true }) return false;
        }
        Fail($"“{owner.Title}” has edits not recorded yet. Mark it as done to record them, or discard them, before {doing}.",
            "Mark it as done", () => _ = ToggleDone(owner.Id));
        return true;
    }

    /// <summary>Adds a sub-task under a task, in its feature, and picks it. Null when there's no such task, or it can't have one now.</summary>
    private string? AddSubTask(string? parentId, string title)
    {
        if (Task(parentId) is not { } parent || SubTaskRefused(parent, "adding a sub-task")) return null;
        StretchPeriodToNow();
        var tid = NewId("t-");
        D.Tasks.Add(new WorkTask { Id = tid, Node = parent.Node, Parent = parent.Id, Title = title, Time = Now });
        SelectTask(tid);
        return tid;
    }

    /// <summary>Creates a feature: under main it branches off the project's original code (r0), else off its parent.</summary>
    private void NewFeature(string? parentNode, string name)
    {
        if (Node(parentNode) is not { } parent || Sol(parent.Project) is not { } s) { Changed?.Invoke(); return; }
        var path = parent.IsTrunk ? name : parent.Feature + "/" + name;
        try
        {
            s.NewFeature(path);
        }
        catch (CgException ex)
        {
            Fail(ex.Message);
            return;
        }
        _nodes = null;
        SelectNode(NodeId(parent.Project, path));
    }

    /// <summary>Renames a feature in ChangeGraph; the tasks in it and under it follow.</summary>
    private void RenameFeature(string? nodeId, string name)
    {
        if (Node(nodeId) is not { Parent: not null } n || Sol(n.Project) is not { } s) { Changed?.Invoke(); return; }
        var from = n.Feature;
        if (name == n.Name) { Changed?.Invoke(); return; }
        string to;
        try
        {
            to = s.RenameFeature(from, name);
        }
        catch (CgException ex)
        {
            Fail(ex.Message);
            return;
        }
        // Everything that names the feature or a feature under it follows.
        string Map(string id)
        {
            var old = NodeId(n.Project, from);
            return id == old ? NodeId(n.Project, to) : id.StartsWith(old + "/", StringComparison.Ordinal) ? NodeId(n.Project, to) + id[old.Length..] : id;
        }
        foreach (var t in D.Tasks) t.Node = Map(t.Node);
        if (Proj(n.Project) is { } owner) Repath(owner, from, to);
        U.Folded = U.Folded.Select(Map).ToList();
        U.Checked = U.Checked.Select(Map).ToList();
        if (U.Node is not null) U.Node = Map(U.Node);
        MovePlaces(Map);
        Commit();
    }

    // ---------- yes-or-no questions ----------

    public void Ask(string title, string text, Action yes, string verb = "Delete")
    {
        Confirm = new Confirmation(title, text, yes, verb);
        Changed?.Invoke();
    }

    public void Answer(bool yes)
    {
        var c = Confirm;
        Confirm = null;
        if (yes) c?.Yes();
        else Changed?.Invoke();
    }

    // ---------- removing ----------

    /// <summary>Takes the project off the list. Its folder and repository stay as they are.</summary>
    public void AskRemoveProject()
    {
        if (Proj(U.Project) is not { } p) return;
        if (AtWork(p.Id) is { } busy) { Fail(busy); return; }
        var nt = D.Tasks.Count(t => ProjectOf(t) == p.Id);
        var edited = D.Tasks.Count(t => ProjectOf(t) == p.Id && t.Own && HasEdits(t));
        Ask("Remove project", $"{p.Name} and its {Plural(nt, "task")} will be removed from the workspace. The folder {p.Folder} and its ChangeGraph repository stay as they are."
            + (edited > 0 ? $" {Plural(edited, "task has", "tasks have")} edits not recorded yet in {(edited == 1 ? "its own folder: they go with it" : "their own folders: they go with them")}, and that can't be undone." : ""), () =>
        {
            if (AtWork(p.Id) is { } now) { Fail(now); return; }
            RemoveTasks(D.Tasks.Where(t => ProjectOf(t) == p.Id).Select(t => t.Id).ToList());
            D.Projects.Remove(p);
            U.Range.Remove(p.Id);
            _solutions.Remove(p.Id);
            foreach (var copy in Copies(p.Id)) DropCopy(copy);
            DropChecks(p);
            SelectProject(D.Projects.FirstOrDefault()?.Id);
        }, "Remove");
    }

    /// <summary>
    /// Deletes a feature and its sub-features from ChangeGraph, with their tasks here. ChangeGraph keeps the changes, and
    /// refuses when that would leave recorded work in no release and no other feature.
    /// </summary>
    /// <param name="what">The feature; by default the one picked in the tree.</param>
    public void AskDeleteNode(FeatureNode? what = null)
    {
        if ((what ?? Node(U.Node)) is not { Parent: not null } n || Sol(n.Project) is not { } s) return;
        var ids = Subtree(n.Id);
        if (AtWork(n.Project, t => ids.Contains(t.Node)) is { } busy) { Fail(busy); return; }
        var nt = D.Tasks.Count(t => ids.Contains(t.Node));
        var edited = D.Tasks.Count(t => ids.Contains(t.Node) && HasEdits(t));
        var subs = ids.Count > 1 ? $", its {Plural(ids.Count - 1, "sub-feature")}" : "";
        // Recordings only these features have (in no release and no other feature): ChangeGraph deletes them only when
        // told to, so the confirmation names them.
        var lost = Safely(() => s.OnlyIn(n.Feature), []);
        var pushed = Proj(n.Project)?.Remote is not null && ids.Any(id => s.IsPushed(Node(id)!.Feature));
        var text = $"/{n.Feature}{subs} and {Plural(nt, "task")} will be deleted. "
                   + (lost.Count == 0
                       ? "Its recorded changes stay, in the releases or other features that have them."
                       : $"{Plural(lost.Count, "recording")} in it {(lost.Count == 1 ? "is" : "are")} in no release and no other feature "
                         + $"({string.Join("; ", lost.Take(5))}{(lost.Count > 5 ? "; …" : "")}), so {(lost.Count == 1 ? "it goes" : "they go")} with it. "
                         + "ChangeGraph keeps the data: 'cg op undo' at the command line brings the feature back.")
                   + (edited > 0 ? $" {Plural(edited, "task has", "tasks have")} edits not recorded yet, which are thrown away." : "")
                   + (pushed ? " Its branch on GitHub stays there." : "");
        Ask("Delete feature", text, () =>
        {
            if (AtWork(n.Project, t => ids.Contains(t.Node)) is { } now) { Fail(now); return; }
            try
            {
                s.DeleteFeature(n.Feature, force: lost.Count > 0);
            }
            catch (CgException ex)
            {
                Fail(ex.Message);
                return;
            }
            RemoveTasks(D.Tasks.Where(t => ids.Contains(t.Node)).Select(t => t.Id).ToList());
            foreach (var id in ids) DropCopy(CopyFolder(n.Project, id[(id.IndexOf(':') + 1)..]));
            if (Proj(n.Project) is { } owner) Repath(owner, n.Feature, null);
            _nodes = null;
            SelectNode(n.Parent);
        });
    }

    /// <summary>Deletes a task and its sub-tasks here. What they recorded stays in the feature; edits not recorded yet are discarded.</summary>
    public void AskDeleteTask()
    {
        if (Task(U.Task) is not { } t) return;
        if (Running.Contains(t.Id)) { Fail(AgentOf(t).Name + " is working on this task. Stop it first."); return; }
        var ids = TaskSubtree(t.Id);
        if (AtWork(ProjectOf(t), x => ids.Contains(x.Id)) is { } busy) { Fail(busy); return; }
        var ns = ids.Count - 1;
        var subs = ns > 0 ? $" and its {Plural(ns, "sub-task")}" : "";
        var p = Proj(ProjectOf(t));
        var pending = PendingOf(t);
        var recorded = ids.Select(Task).OfType<WorkTask>().Sum(x => x.Recordings.Count);
        var kept = ids.Select(Task).Any(x => x?.Kept is not null);
        var text = $"{t.Title}{subs} will be deleted."
                   + (recorded > 0 ? $" What it recorded ({Plural(recorded, "recording")}) stays in /{FeatureOf(t)}." : "")
                   + (ids.Select(Task).Any(x => x?.Cg is not null) ? " ChangeGraph keeps its name, the replies and the chat with the repository." : "")
                   + (pending.Count > 0 ? $" Its edits not recorded yet ({Plural(pending.SelectMany(x => x.Folder.DirtyFiles()).Distinct().Count(), "file")}) are thrown away." : "")
                   + (kept ? " The rejected edits kept with it go too." : "")
                   + " This can't be undone."
                   + (t.Done || IsQuestion(t) ? "" : " To keep it in the list with its chat and its edits, reject it instead.");
        Ask("Delete task", text, () =>
        {
            if (AtWork(ProjectOf(t), x => ids.Contains(x.Id)) is { } now) { Fail(now); return; }
            // Those in folders of their own go with the folders.
            if (pending.Exists(x => !x.Task.Own))
            {
                try { Sol(ProjectOf(t))!.Change(r => r.Discard()); }
                catch (CgException ex) { Fail(ex.Message); return; }
            }
            if (p is not null && p.Editing is { } editing && ids.Contains(editing)) p.Editing = null;
            // Its recordings stay in the repository, and don't come back as tasks from there.
            p?.Adopted.AddRange(ids.Select(Task).OfType<WorkTask>().SelectMany(x => x.Recordings).Select(r => r.Group).Except(p.Adopted).ToList());
            RemoveTasks(ids);
            SelectTask(t.Parent is not null && Task(t.Parent) is not null ? t.Parent : null);
        });
    }

    /// <summary>Throws away the solution folder's edits that are not recorded: its files go back to the current feature's.</summary>
    public void AskDiscardEdits(string projectId)
    {
        if (Proj(projectId) is not { } p || Sol(projectId) is not { } s || IsInUse(projectId) || !s.IsDirty) return;
        var files = s.DirtyFiles();
        Ask("Discard edits", $"The edits not recorded yet in the solution folder, in {Plural(files.Count, "file")} ({string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")}), will be thrown away: the files go back to /{s.Head}. This can't be undone.", () =>
        {
            try { s.Change(r => r.Discard()); }
            catch (CgException ex) { Fail(ex.Message); return; }
            p.Editing = null;
            Commit();
        }, "Discard");
    }

    private void RemoveTasks(List<string> ids)
    {
        var s = ids.ToHashSet();
        // What a task only asked for goes with it; what was begun stays.
        s.UnionWith(D.Tasks.Where(t => t is { AskedBy: { } by, Queued: not null } && s.Contains(by)).Select(t => t.Id).ToList());
        var projects = D.Tasks.Where(t => s.Contains(t.Id)).Select(ProjectOf).Distinct().ToList();
        foreach (var t in D.Tasks.Where(t => s.Contains(t.Id)))
        {
            DropFolder(t);
            DropKept(t);
        }
        foreach (var t in D.Tasks.Where(t => t.Handing is { } h && s.Contains(h.Task) && !s.Contains(t.Id)).ToList())
        {
            var waited = !t.Handing!.Self;
            t.Handing = null;
            if (!waited) continue;
            Say(t, "note", "The task with the change this one waited for was deleted. Say how to go on.");
            JobEnds(t, null);
        }
        D.Tasks.RemoveAll(t => s.Contains(t.Id));
        foreach (var p in projects.Where(p => Proj(p) is not null)) NextAsked(p);
    }

    // ---------- projects ----------

    public void BeginProjectForm(string mode)
    {
        Edit = null;
        var p = mode is "settings" or "plan" ? Proj(U.Project) : null;
        var s = mode == "plan" ? Sol(p?.Id) : null;
        if (mode == "plan" && (p is null || s is null)) { Fail(p is null ? "Pick a project first." : ProjectProblem(p.Id) ?? "The project can't be opened."); return; }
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
            Agent = Agents.Of(p?.Agent).Id,
            Setups = new(p?.AgentSetups ?? []),
            Step = mode == "plan" ? "describe" : "details",
            Opened = s,
            Description = s is null ? "" : p!.Purposes.GetValueOrDefault(s.Trunk, ""),
            Asked = s is not null && Task(U.Task) is { } asked && s.IsTrunk(FeatureOf(asked)) ? asked.Id : null,
        };
        Changed?.Invoke();
    }

    /// <summary>Where a new project goes unless another place is chosen: beside the last project added, else the usual place for code.</summary>
    private string DefaultLocation()
    {
        if (D.Projects.LastOrDefault() is { } last && Path.GetDirectoryName(last.Folder.TrimEnd('\\', '/')) is { Length: > 0 } beside) return beside;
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
        if (Making) return;   // it is done in a moment, and half a project is no use
        Stop(PlanKey);
        if (PForm is { } made) UnmakeFolder(made);
        PForm = null;
        Changed?.Invoke();
    }

    /// <summary>Fills in the folder from the folder picker, and the name from the folder when none was typed.</summary>
    public void PickedFolder(string folder)
    {
        if (PForm is null) return;
        if (PForm.Mode == "new")
        {
            PForm.Location = folder;
            Changed?.Invoke();
            return;
        }
        PForm.Folder = folder;
        if (PForm.Name.Length == 0) PForm.Name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        Changed?.Invoke();
    }

    public void SaveProjectForm()
    {
        if (PForm is not { } f) return;
        var folder = f.Folder.Trim().Trim('"');
        var name = f.Name.Trim();
        var commands = f.Commands.Split('\n').Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();
        var remote = f.Remote.Trim();
        if (f.Setup.Model is { } model && !Agents.IsModelName(model))
        {
            Fail($"“{model}” can't be a model's name: use letters, digits and . _ - : / @ [ ], starting with a letter or digit.");
            return;
        }

        if (f.Mode == "settings")
        {
            if (Proj(f.ProjectId) is not { } p) return;
            var prepare = CommandCatalog.Lines(f.Prepare).Distinct().ToList();
            if (prepare.Find(c => CommandProblem(c) is not null) is { } bad) { Fail($"“{bad}” can't be run in new task folders: {CommandProblem(bad)}"); return; }
            var checks = CommandCatalog.Lines(f.Checks).Distinct().ToList();
            if (checks.Find(c => CommandProblem(c) is not null) is { } not) { Fail($"“{not}” can't be a check: {CommandProblem(not)}"); return; }
            p.Commands = commands;
            SetChecks(p, checks);
            p.Copies = CommandCatalog.Lines(f.Copies).Distinct().ToList();
            p.Prepare = prepare;
            UseAgent(p, f);
            if (name.Length > 0) p.Name = name;
            if ((p.Remote ?? "") != remote)
            {
                try { Sol(p.Id)?.SetRemote(remote); }
                catch (CgException ex) { Fail(ex.Message); return; }
                p.Remote = remote.Length > 0 ? remote : null;
            }
            PForm = null;
            Commit();
            return;
        }

        if (f.Mode == "new")
        {
            if (name.Length == 0) { Fail("Name the project: its folder is named after it."); return; }
            if (!IsFolderName(name))
            {
                Fail($"\"{name}\" can't be a folder's name: leave out \\ / : * ? \" < > |, don't end it with a dot or space, and don't use a device name such as CON or NUL.");
                return;
            }
            if (f.Location.Trim().Length == 0) { Fail("Choose where to make the project's folder."); return; }
            if (NewFolder(f) is not { } made) { Fail($"{f.Location.Trim()} isn't a folder path."); return; }
            if (D.Projects.Any(p => string.Equals(Path.GetFullPath(p.Folder), made, StringComparison.OrdinalIgnoreCase)))
            {
                Fail($"{made} is already in the workspace.");
                return;
            }
            if (Directory.Exists(made) && Directory.EnumerateFileSystemEntries(made).Any())
            {
                Fail($"{made} is already there, with files in it. Choose another name or place, or use Open to add that folder.");
                return;
            }
            if (Solution.InsideOf(made) is { } outer)
            {
                Fail($"{made} would be inside the git repository {outer}, and a project needs one of its own. Choose another place, or use Open to add that folder.");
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
                Fail($"{made} couldn't be made: {ex.Message}");
                return;
            }
            // On to describing it, so the agent can plan its first features (or skip that).
            f.Folder = made;
            f.Name = name;
            f.Step = "describe";
            Problem = null;
            Commit();
            return;
        }

        if (folder.Length == 0) { Fail("Choose the solution's folder."); return; }
        folder = Path.GetFullPath(folder);
        if (D.Projects.Any(p => string.Equals(Path.GetFullPath(p.Folder), folder, StringComparison.OrdinalIgnoreCase)))
        {
            Fail($"{folder} is already in the workspace.");
            return;
        }
        if (name.Length == 0) name = Path.GetFileName(folder.TrimEnd('\\', '/'));

        if (f.Mode == "clone")
        {
            if (remote.Length == 0) { Fail("Give the GitHub repository's address to clone."); return; }
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Fail($"{folder} isn't empty. Clone into a new or empty folder.");
                return;
            }
            Busy = $"Cloning {remote}…";
            Commit();
            Background(() => Solution.Clone(remote, folder), s =>
            {
                Busy = null;
                if (PForm == f && s.WorkFeatures().Count == 0) Describe(f, folder, name, s);
                else AddProject(name, folder, remote, commands, s, f);
            });
            return;
        }

        if (!Directory.Exists(folder)) { Fail($"The folder {folder} is not there."); return; }
        if (Solution.InsideOf(folder) is { } top)
        {
            Fail($"{folder} is inside the git repository {top}, and a project needs one of its own. Open that folder instead.");
            return;
        }
        if (Solution.IsRepository(folder) || Solution.IsStartedElsewhere(folder))
        {
            try
            {
                var s = Solution.IsRepository(folder) ? Solution.Open(folder) : Solution.Init(folder);
                // Started here before, but with nothing in it yet: it is described like a new one.
                if (s.WorkFeatures().Count == 0) Describe(f, folder, name, s);
                else AddProject(name, folder, remote, commands, s, f);
            }
            catch (Exception ex) when (ex is CgException or IOException) { Fail(ex.Message); }
            return;
        }
        Describe(f, folder, name, null);
    }

    /// <summary>On to describing the project, so that the agent can plan its first features (or that can be skipped).</summary>
    private void Describe(ProjectForm f, string folder, string name, Solution? opened)
    {
        f.Folder = folder;
        f.Name = name;
        f.Opened = opened;
        f.Step = "describe";
        Problem = null;
        Commit();
    }

    /// <summary>Gives a project the agent, model and effort chosen in the dialog.</summary>
    private static void UseAgent(Project p, ProjectForm f)
    {
        p.Agent = f.Agent == Agents.Claude.Id ? null : f.Agent;
        p.AgentSetups = f.Setups.Where(x => x.Value != new AgentSetup()).ToDictionary(x => x.Key, x => x.Value);
    }

    internal Project AddProject(string name, string folder, string remote, List<string> commands, Solution s, ProjectForm f)
    {
        var p = new Project { Id = NewId("p-"), Name = name, Folder = folder, Commands = commands };
        UseAgent(p, f);
        if (remote.Length > 0)
        {
            try
            {
                s.SetRemote(remote);
                p.Remote = remote;
            }
            catch (CgException ex) { Problem = new Problem(ex.Message); }
        }
        else p.Remote = s.Remote;
        _solutions[p.Id] = s;
        D.Projects.Add(p);
        _nodes = null;   // read before it was there
        Safely(() => Adopt(p, s), false);
        PForm = null;
        Busy = null;
        SelectProject(p.Id);
        return p;
    }
}
