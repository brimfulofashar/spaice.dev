using System.Text.Json.Serialization;

namespace spaice.dev.App.Model;

// The app's own data: projects (solution folders), tasks with their prompts, what the agent wrote about files, and
// where the user left off. The solutions' features and file changes live in each solution's ChangeGraph repository,
// not here.

public sealed class Workspace
{
    /// <summary>2: projects are ChangeGraph repositories. Data of the version-1 prototype (simulated changes) is not read.</summary>
    [JsonPropertyName("v")] public int Version { get; set; } = 2;
    [JsonPropertyName("projects")] public List<Project> Projects { get; set; } = [];
    [JsonPropertyName("tasks")] public List<WorkTask> Tasks { get; set; } = [];
    [JsonPropertyName("ui")] public UiState Ui { get; set; } = new();
}

/// <summary>A solution folder holding a ChangeGraph repository.</summary>
public sealed class Project
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
    /// <summary>The GitHub (or other git) repository the solution is shared through, as ChangeGraph's remote "origin".</summary>
    [JsonPropertyName("remote")] public string? Remote { get; set; }
    /// <summary>Shell commands the agent may run in this solution, such as "dotnet build" (each allows that command with any arguments).</summary>
    [JsonPropertyName("cmds")] public List<string> Commands { get; set; } = [];
    /// <summary>Files and folders git ignores that each task's folder gets a copy of, such as ".env": a new folder has only what is recorded.</summary>
    [JsonPropertyName("copies")] public List<string> Copies { get; set; } = [];
    /// <summary>Commands run in each task's new folder before the agent starts, such as "npm install".</summary>
    [JsonPropertyName("prepare")] public List<string> Prepare { get; set; } = [];
    /// <summary>Commands that have to pass with everything recorded in a feature, such as "dotnet test": run after each task that is recorded.</summary>
    [JsonPropertyName("checks")] public List<string> Checks { get; set; } = [];
    /// <summary>How each feature's last check went (feature path → result).</summary>
    [JsonPropertyName("checked")] public Dictionary<string, FeatureCheck> Checked { get; set; } = [];
    /// <summary>How it went when ticked features were built together last; null while that is going on, too.</summary>
    [JsonPropertyName("together")] public TogetherCheck? Together { get; set; }
    /// <summary>A folder on this computer, or one it sees, that each release is put into as well; null for none.</summary>
    [JsonPropertyName("releaseTo")] public string? ReleaseTo { get; set; }
    /// <summary>What goes there of what the build made, such as "dist"; when there is none, the release's own files.</summary>
    [JsonPropertyName("outputs")] public List<string> Outputs { get; set; } = [];
    /// <summary>The coding agent new tasks work with, by its id (see <see cref="Services.Agents"/>); null for Claude Code.</summary>
    [JsonPropertyName("agent")] public string? Agent { get; set; }
    /// <summary>The model and effort chosen for each agent, by its id: kept when another is picked, for the tasks that carry on with it.</summary>
    [JsonPropertyName("agents")] public Dictionary<string, AgentSetup> AgentSetups { get; set; } = [];
    /// <summary>What each feature is for (feature path → one sentence), as planned when the project was created.</summary>
    [JsonPropertyName("purposes")] public Dictionary<string, string> Purposes { get; set; } = [];
    /// <summary>Who works in each feature, and what they should know (feature path → role); those that aren't here go by the feature they are in, or the project.</summary>
    [JsonPropertyName("roles")] public Dictionary<string, FeatureRole> Roles { get; set; } = [];
    /// <summary>
    /// The files and folders ("src/Shop/") of the original code that mainly belong to each feature; under main, those that
    /// belong to none although a folder above them does. Only a label (see <see cref="Services.FileOwners"/>).
    /// </summary>
    [JsonPropertyName("files")] public Dictionary<string, List<string>> Files { get; set; } = [];
    /// <summary>The features each feature's original code uses. Only shown: every feature starts with all of that code, so none has to go along with another for it.</summary>
    [JsonPropertyName("links")] public Dictionary<string, List<string>> Links { get; set; } = [];
    /// <summary>The features in the order the user arranged them; others follow, by name. It counts among features under the same parent.</summary>
    [JsonPropertyName("order")] public List<string> Order { get; set; } = [];
    /// <summary>
    /// The task that works in the solution folder itself and whose prompts made the edits not recorded yet there: only one
    /// that was begun before tasks had folders of their own (see <see cref="WorkTask.Own"/>).
    /// </summary>
    [JsonPropertyName("editing")] public string? Editing { get; set; }
    /// <summary>
    /// Recordings made outside this app (with the cg command line, or on another computer) that were turned into done
    /// tasks here, by group: so one whose task was deleted doesn't come back.
    /// So are deleted tasks themselves, by their ids in ChangeGraph: a rejected one has no recording.
    /// </summary>
    [JsonPropertyName("adopted")] public List<string> Adopted { get; set; } = [];
}

/// <summary>How the check of a feature went last, and what was recorded in it since it passed.</summary>
public class FeatureCheck
{
    /// <summary>The newest commit of the feature then; null while it hasn't been checked.</summary>
    [JsonPropertyName("commit")] public string? Commit { get; set; }
    [JsonPropertyName("t")] public long Time { get; set; }
    /// <summary>The commands it was checked with, one per line.</summary>
    [JsonPropertyName("with")] public string With { get; set; } = "";
    /// <summary>The command that didn't pass; null when all did.</summary>
    [JsonPropertyName("failed")] public string? Failed { get; set; }
    /// <summary>What that command ended with; null when it couldn't be started.</summary>
    [JsonPropertyName("code")] public int? Code { get; set; }
    /// <summary>The end of what that command said.</summary>
    [JsonPropertyName("said")] public string? Said { get; set; }
    /// <summary>The tasks recorded since it last passed, oldest first.</summary>
    [JsonPropertyName("tasks")] public List<string> Tasks { get; set; } = [];
}

/// <summary>How it went when ticked features were built together, before a release.</summary>
public sealed class TogetherCheck : FeatureCheck
{
    /// <summary>What was put together: each feature with its newest commit then, and what they were built on.</summary>
    [JsonPropertyName("of")] public string Of { get; set; } = "";
    /// <summary>What the tasks that are to make it pass know it by.</summary>
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// <summary>The features that were ticked for it.</summary>
    [JsonPropertyName("ticked")] public List<string> Ticked { get; set; } = [];
    /// <summary>All that were put together: those, and the ones they bring along.</summary>
    [JsonPropertyName("features")] public List<string> Features { get; set; } = [];
    /// <summary>The release they were built on; null for the original code.</summary>
    [JsonPropertyName("on")] public string? On { get; set; }
    /// <summary>Why they don't pass, as the agent that was asked found out, until the user has answered.</summary>
    [JsonPropertyName("cause")] public string? Cause { get; set; }
    /// <summary>What it would change, and in which of them; none when the cause isn't in the code.</summary>
    [JsonPropertyName("fix")] public List<PlanPart> Fix { get; set; } = [];
}

/// <summary>For a task that is to make features pass that failed when they were built together: what is built again once it is done.</summary>
public sealed class Mending
{
    /// <summary>The build that failed: tasks with the same one are parts of one fix.</summary>
    [JsonPropertyName("check")] public string Check { get; set; } = "";
    [JsonPropertyName("ticked")] public List<string> Ticked { get; set; } = [];
    [JsonPropertyName("on")] public string? On { get; set; }
    /// <summary>The folder that has them together, for its agent to read.</summary>
    [JsonPropertyName("folder")] public string Folder { get; set; } = "";
}

/// <summary>
/// The role of whoever works in a feature. It isn't an agent that runs: each task there starts a conversation of its own
/// in this role, and several can at once.
/// </summary>
public sealed class FeatureRole
{
    /// <summary>The coding agent new tasks there work with, by its id; null for the one of the feature it is in, or the project's.</summary>
    [JsonPropertyName("agent")] public string? Agent { get; set; }
    /// <summary>The model and effort for each agent, by its id, where they are to be others than the project's.</summary>
    [JsonPropertyName("agents")] public Dictionary<string, AgentSetup> Setups { get; set; } = [];
    /// <summary>What earlier work there found that the next one should know, each in a sentence or two: by the user, or by the agent when its work was recorded.</summary>
    [JsonPropertyName("notes")] public List<string> Notes { get; set; } = [];
}

/// <summary>A change in another feature that a task needs before it can go on.</summary>
public sealed class HandOver
{
    /// <summary>The task it is recorded with, in the other feature. What is to be done is that task's <see cref="WorkTask.Queued"/> until it is begun.</summary>
    [JsonPropertyName("task")] public string Task { get; set; } = "";
    /// <summary>
    /// What was settled about it: "theirs" (it runs in the other feature's own role, after the work that was going on
    /// there), "wait" (until the edits there are recorded) or "go" (beside them); null when nothing had to be.
    /// </summary>
    [JsonPropertyName("way")] public string? Way { get; set; }
    /// <summary>Whether the task that asked makes the change itself, in the other task's folder, and doesn't wait.</summary>
    [JsonPropertyName("self")] public bool Self { get; set; }
    /// <summary>Why the user has to say that it may go on: "many" (there were many since their last prompt) or "paused" (the app was closed meanwhile).</summary>
    [JsonPropertyName("hold")] public string? Hold { get; set; }
}

/// <summary>How a project uses an agent. Null leaves it to the agent's own default.</summary>
public sealed record AgentSetup
{
    [JsonPropertyName("model")] public string? Model { get; init; }
    [JsonPropertyName("effort")] public string? Effort { get; init; }
}

/// <summary>
/// A feature or sub-feature as the trees show it, made from the project's ChangeGraph features (not saved).
/// Its id is "project:feature/path". The trunk ("main") is the root: it holds the releases and no work, and the top-level
/// features are shown under it.
/// </summary>
public sealed class FeatureNode
{
    public string Id { get; init; } = "";
    public string Project { get; init; } = "";
    public string? Parent { get; init; }
    /// <summary>The last part of the feature's path.</summary>
    public string Name { get; init; } = "";
    /// <summary>The ChangeGraph feature path ("Shop/Banner").</summary>
    public string Feature { get; init; } = "";
    /// <summary>It is the branch that holds the releases, not a feature to work in.</summary>
    public bool IsTrunk { get; init; }
}

/// <summary>A set of prompts to the agent that change the solution's files, within one feature.</summary>
public sealed class WorkTask
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    /// <summary>The feature's node id: "project:feature/path".</summary>
    [JsonPropertyName("node")] public string Node { get; set; } = "";
    /// <summary>The parent task, for a sub-task.</summary>
    [JsonPropertyName("parent")] public string? Parent { get; set; }
    [JsonPropertyName("title")] public string Title { get; set; } = "";
    /// <summary>Whether its title is only the first line of what it is to do, since neither its agent nor the user has named it yet.</summary>
    [JsonPropertyName("unnamed")] public bool Unnamed { get; set; }
    [JsonPropertyName("t")] public long Time { get; set; }
    /// <summary>Whether it is closed: recorded, or rejected.</summary>
    [JsonPropertyName("done")] public bool Done { get; set; }
    /// <summary>Whether it was closed without recording what it had changed (it is <see cref="Done"/> as well): kept for its history.</summary>
    [JsonPropertyName("rejected")] public bool Rejected { get; set; }
    /// <summary>For a task that was only rejected along with another, above it or whose plan it is a part of: that task. The two are taken up again together.</summary>
    [JsonPropertyName("rejectedWith")] public string? RejectedWith { get; set; }
    /// <summary>Why the user rejected it, empty when they didn't say. Taken up again it stays until the agent, which saw none of it, was told; else null.</summary>
    [JsonPropertyName("rejectedFor")] public string? RejectedFor { get; set; }
    /// <summary>For a rejected task with edits: the commit they were made on. The edits are kept beside the app's data (see KeptEdits).</summary>
    [JsonPropertyName("kept")] public string? Kept { get; set; }
    [JsonPropertyName("msgs")] public List<Message> Messages { get; set; } = [];
    /// <summary>The agent's session the task's prompts continue, so each prompt sees the earlier ones.</summary>
    [JsonPropertyName("session")] public string? Session { get; set; }
    /// <summary>The agent whose session it is, by its id: only it can continue it. Null with a session is Claude Code (the only one there was).</summary>
    [JsonPropertyName("agent")] public string? Agent { get; set; }
    /// <summary>The local model that worked on it last; null when none did.</summary>
    [JsonPropertyName("model")] public string? Model { get; set; }
    /// <summary>
    /// Whether it works in a folder of its own. A task begun before there were such folders stays in the solution folder:
    /// an agent finds a conversation again only in the folder it was held in.
    /// </summary>
    [JsonPropertyName("own")] public bool Own { get; set; }
    /// <summary>The commit of its feature that its folder's edits are made on; null while it has no folder.</summary>
    [JsonPropertyName("base")] public string? Base { get; set; }
    /// <summary>Whether its folder had edits not recorded yet when it was last looked at.</summary>
    [JsonPropertyName("edited")] public bool Edited { get; set; }
    /// <summary>The agent's final reply to the latest prompt.</summary>
    [JsonPropertyName("reply")] public string? Reply { get; set; }
    /// <summary>Where the agent proposes the new task's work goes, when it spreads beyond its feature: waiting for approval.</summary>
    [JsonPropertyName("plan")] public List<PlanPart>? Plan { get; set; }
    /// <summary>The approved plan, in the order its parts are built: each part's task, this one last.</summary>
    [JsonPropertyName("parts")] public List<PlanPart>? Parts { get; set; }
    /// <summary>For a task made from another's plan: that task.</summary>
    [JsonPropertyName("partOf")] public string? PartOf { get; set; }
    /// <summary>For a task another one asked for, in a feature it needs a change in: that task.</summary>
    [JsonPropertyName("askedBy")] public string? AskedBy { get; set; }
    /// <summary>The change in another feature this task needs, until it is there.</summary>
    [JsonPropertyName("handing")] public HandOver? Handing { get; set; }
    /// <summary>How many changes in other features followed from this task since the user's last prompt.</summary>
    [JsonPropertyName("asked")] public int Asked { get; set; }
    /// <summary>Whether it is recorded by itself once its agent has finished: until the user prompts it, or something goes wrong.</summary>
    [JsonPropertyName("auto")] public bool Auto { get; set; }
    /// <summary>The prompt sent to the agent when its turn in the plan comes, or that of a change another task asked for; null once sent.</summary>
    [JsonPropertyName("queued")] public string? Queued { get; set; }
    /// <summary>Features (not its own parents) whose recorded work the task takes into its feature before it starts, to build on.</summary>
    [JsonPropertyName("uses")] public List<string> Uses { get; set; } = [];
    /// <summary>For a task that is to make features pass together; null for any other.</summary>
    [JsonPropertyName("mends")] public Mending? Mends { get; set; }
    /// <summary>The task's id in ChangeGraph, which keeps it with the repository; null until it does.</summary>
    [JsonPropertyName("cg")] public string? Cg { get; set; }
    /// <summary>The title ChangeGraph had last: when the task's is another, it was renamed here.</summary>
    [JsonPropertyName("cgTitle")] public string? CgTitle { get; set; }
    /// <summary>Whether it was rejected, or taken up again, since ChangeGraph was told how it stands.</summary>
    [JsonPropertyName("untold")] public bool Untold { get; set; }
    /// <summary>What ChangeGraph calls the task's chat, once it keeps that.</summary>
    [JsonPropertyName("cgChat")] public string? CgChat { get; set; }
    /// <summary>The file changes recorded into the feature each time the task was completed.</summary>
    [JsonPropertyName("recs")] public List<Recording> Recordings { get; set; } = [];

    /// <summary>The project it is in, by its id.</summary>
    [JsonIgnore] public string Project => Node[..Node.IndexOf(':')];

    /// <summary>The ChangeGraph feature it works in.</summary>
    [JsonIgnore] public string Feature => Node[(Node.IndexOf(':') + 1)..];

    // ---------- its name ----------

    /// <summary>What it is called where others can read it: in commits, and on GitHub. What the user typed isn't for them.</summary>
    [JsonIgnore] public string PublicName => Unnamed ? $"Task in /{Feature}" : Title;

    public void Call(string name) => (Title, Unnamed) = (name, false);

    // ---------- its chat ----------

    /// <summary>Adds to its chat; for <paramref name="who"/>, see <see cref="Message.Who"/>.</summary>
    public void Say(string who, string text)
        => Messages.Add(new Message { Who = who, Text = text, Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), By = who is "claude" or "step" or "tool" ? Model : null });

    /// <summary>The agent's final reply: what it said along the way is shown small, and this is the answer.</summary>
    /// <param name="shown">What of it is shown, where some of it is told another way.</param>
    public void Answered(string reply, string shown)
    {
        if (shown.Length > 0) Reply = shown;
        if (Messages.LastOrDefault(m => m.Who is "step" or "claude") is { Who: "step" } last && last.Text.Trim() == reply.Trim())
        {
            if (shown.Length > 0) (last.Who, last.Text) = ("claude", shown);
            else Messages.Remove(last);
        }
        else if (shown.Length > 0) Say("claude", shown);
    }

    /// <summary>Keeps the agent's session, so that its next prompt goes on from there: only that agent can.</summary>
    public void KeepSession(string agent, string? session)
    {
        if (session is null) return;
        if (agent != Agent) Model = null;
        (Session, Agent) = (session, agent);
    }

    public void ForgetSession() => Session = Agent = Model = null;

    /// <summary>The user has a say now: what follows from here is counted anew, and recorded when they say so.</summary>
    public void Prompted() => (Asked, Auto) = (0, false);

    // ---------- its folder ----------

    /// <summary>It works in a folder, whose edits are made on that commit of its feature.</summary>
    public void WorksOn(string commit, bool edited) => (Base, Edited) = (commit, edited);

    public void LeavesFolder() => (Base, Edited) = (null, false);

    // ---------- how it ends ----------

    /// <summary>Whether it was closed and nothing of it was recorded, ever.</summary>
    [JsonIgnore] public bool LeftNothing => this is { Rejected: true, Recordings.Count: 0 };

    /// <summary>Closes it, with what it changed recorded. A change it made elsewhere itself stays a task of its own.</summary>
    public void Complete() => (Done, Auto, RejectedFor, Handing) = (true, false, null, null);

    /// <summary>Closes it without recording what it changed.</summary>
    /// <param name="with">The task it is rejected along with, if it is.</param>
    /// <param name="why">The user's reason, empty when they didn't say.</param>
    /// <param name="kept">Whether the edits it had are kept beside the app's data.</param>
    public void Reject(WorkTask? with, string why, bool kept)
        => (Done, Rejected, RejectedWith, RejectedFor, Auto, Kept, Untold) = (true, true, with?.Id, why, false, kept ? Base : null, true);

    /// <summary>Opens it again. Why it was rejected stays until its agent was told.</summary>
    public void Reopen() => (Done, Untold, Rejected, RejectedWith) = (false, Untold || Rejected, false, null);

    /// <summary>Someone else took it up after it was rejected, and recorded something for it.</summary>
    public void DoneElsewhere() => (Done, Untold, Rejected, RejectedWith) = (true, false, false, null);

    // ---------- its plan ----------

    /// <summary>A plan for its prompt waits for approval; the prompt is sent when that comes.</summary>
    public void Plans(List<PlanPart> plan, string prompt) => (Plan, Queued) = (plan, prompt);

    /// <summary>The plan is approved: this task does its own part, last.</summary>
    public void Follows(List<PlanPart> plan) => (Parts, Plan) = (plan, null);

    // ---------- a change it needs in another feature ----------

    /// <summary>It waits for a change made by another task.</summary>
    public void WaitFor(WorkTask change, string? way = null, string? hold = null) => Handing = new HandOver { Task = change.Id, Way = way, Hold = hold };

    /// <summary>It waits for nothing any more; returns whether it did, and didn't make that change itself.</summary>
    public bool StopWaiting()
    {
        var waited = Handing is { Self: false };
        Handing = null;
        return waited;
    }
}

/// <summary>One completion of a task: the ChangeGraph recording (group of changes) it made.</summary>
public sealed class Recording
{
    [JsonPropertyName("group")] public string Group { get; set; } = "";
    [JsonPropertyName("t")] public long Time { get; set; }
    /// <summary>The agent's final reply at the time, shown as why the files changed.</summary>
    [JsonPropertyName("reply")] public string? Reply { get; set; }
    /// <summary>
    /// "About this file", as the agent wrote it after the recording: path → Markdown, for the files it created and
    /// those whose purpose or behaviour it changed. A file it changed without changing what it is for keeps its description.
    /// </summary>
    [JsonPropertyName("about")] public Dictionary<string, string> About { get; set; } = [];
    /// <summary>Whether it was pushed to the project's GitHub repository.</summary>
    [JsonPropertyName("pushed")] public bool Pushed { get; set; }
}

/// <summary>One part of a task's work, in the feature it belongs in.</summary>
public sealed class PlanPart
{
    /// <summary>The feature's full path, such as "ContentComponents/CallToAction".</summary>
    [JsonPropertyName("feature")] public string Feature { get; set; } = "";
    /// <summary>Whether the plan makes the feature.</summary>
    [JsonPropertyName("new")] public bool New { get; set; }
    /// <summary>A new feature's purpose.</summary>
    [JsonPropertyName("purpose")] public string Purpose { get; set; } = "";
    /// <summary>The files and folders there already that mainly belong to a new feature.</summary>
    [JsonPropertyName("files")] public List<string> Files { get; set; } = [];
    /// <summary>What its task is called; empty when the agent didn't say.</summary>
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>What to build there; empty when it is there already.</summary>
    [JsonPropertyName("work")] public string Work { get; set; } = "";
    /// <summary>The features (other than its own parents) it builds on.</summary>
    [JsonPropertyName("uses")] public List<string> Uses { get; set; } = [];
    /// <summary>Other features of the plan that its own uses already, itself or through others: it is built after those too.</summary>
    [JsonPropertyName("after")] public List<string> After { get; set; } = [];
    /// <summary>The task doing it, once the plan is approved.</summary>
    [JsonPropertyName("task")] public string? Task { get; set; }
}

public sealed class Message
{
    /// <summary>"you", "claude" (its final reply), "step" (what it said along the way), "tool" (what it did), "note" (what the app did) or "error".</summary>
    [JsonPropertyName("who")] public string Who { get; set; } = "you";
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("t")] public long Time { get; set; }
    /// <summary>The local model that said or did it; null for an agent with a name of its own.</summary>
    [JsonPropertyName("by"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? By { get; set; }
}

/// <summary>What is picked and folded, kept with the data so the app opens where it was left.</summary>
public sealed class UiState
{
    [JsonPropertyName("p")] public string? Project { get; set; }
    [JsonPropertyName("n")] public string? Node { get; set; }
    [JsonPropertyName("t")] public string? Task { get; set; }
    [JsonPropertyName("f")] public string? File { get; set; }
    /// <summary>The picked version in History: a ChangeGraph change id, "pending" for edits not recorded yet, or null for the task's own.</summary>
    [JsonPropertyName("h")] public string? Version { get; set; }
    /// <summary>The version the diff compares with; null for the file just before the picked version.</summary>
    [JsonPropertyName("cmp")] public string? Compare { get; set; }
    [JsonPropertyName("folded")] public List<string> Folded { get; set; } = [];
    /// <summary>The features ticked in the tree, to publish or release: node ids.</summary>
    [JsonPropertyName("checked")] public List<string> Checked { get; set; } = [];
    [JsonPropertyName("tfold")] public List<string> TaskFolded { get; set; } = [];
    [JsonPropertyName("full")] public bool WholeFile { get; set; }
    /// <summary>How many agents may work at once; further prompts wait for their turn.</summary>
    [JsonPropertyName("atOnce")] public int AtOnce { get; set; } = 3;
    /// <summary>Blades the user resized: title → width.</summary>
    [JsonPropertyName("widths")] public Dictionary<string, double> Widths { get; set; } = [];
    /// <summary>Blades folded to a strip, by title.</summary>
    [JsonPropertyName("shut")] public List<string> Collapsed { get; set; } = [];
    /// <summary>Which blades beside the chat were folded before the last of them was, to open the others again when the chat leaves full width.</summary>
    [JsonPropertyName("shutBefore")] public List<string> CollapsedBefore { get; set; } = [];
    /// <summary>The diff in one column instead of side by side.</summary>
    [JsonPropertyName("inline")] public bool InlineDiff { get; set; }
    /// <summary>"list" or "tree".</summary>
    [JsonPropertyName("fview")] public string FilesView { get; set; } = "list";
    /// <summary>Folders opened or closed in the tree view: "project:folder path" → open.</summary>
    [JsonPropertyName("dopen")] public Dictionary<string, bool> DirOpen { get; set; } = [];
    /// <summary>Cards of the Changes blade that are folded: "about", "diff" or "why" → shut.</summary>
    [JsonPropertyName("ctxShut")] public Dictionary<string, bool> ContextShut { get; set; } = [];
    /// <summary>The period filter per project: [from, to] in Unix milliseconds, null for an open end.</summary>
    [JsonPropertyName("range")] public Dictionary<string, long?[]> Range { get; set; } = [];
    /// <summary>The window's colours: "light" or "dark", or null to follow the system.</summary>
    [JsonPropertyName("theme")] public string? Theme { get; set; }
    /// <summary>Where the server for local models is, when the user chose another place than the usual one.</summary>
    [JsonPropertyName("server")] public string? Server { get; set; }
    /// <summary>What was typed in the prompt, oldest first: ↑ and ↓ go through it, Ctrl+R searches it.</summary>
    [JsonPropertyName("hist")] public List<string> History { get; set; } = [];
    /// <summary>The slash commands the agent said it has (in its first event), without the "/".</summary>
    [JsonPropertyName("agentCmds")] public List<string> AgentCommands { get; set; } = [];
}
