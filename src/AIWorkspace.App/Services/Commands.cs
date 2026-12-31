namespace AIWorkspace.App.Services;

/// <summary>
/// A command typed after "/" in the prompt. The same list serves the prompt now, and the command palette, keyboard
/// shortcuts and a command-line program later: whatever the user can click, they can also type.
/// </summary>
/// <param name="Name">What follows the "/", e.g. "cd".</param>
/// <param name="Args">How its arguments are written, for the help, e.g. "&lt;feature&gt;".</param>
/// <param name="Help">What it does, in a few words.</param>
/// <param name="Run">Runs it with the text after its name; the task is done when the command is.</param>
public sealed record SpaiceCommand(string Name, string Args, string Help, Func<WorkspaceStore, string, Task> Run);

/// <summary>spaice's own slash commands.</summary>
public static class SpaiceCommands
{
    public static readonly IReadOnlyList<SpaiceCommand> All =
    [
        new("help", "[command]", "List the commands, or explain one", (s, a) => s.CmdHelp(a)),
        // where you are
        new("cd", "[project:][/path | name | ..]", "Go to a feature (or a project); .. leaves an open task for its feature, or a feature for the one it is in; on its own, the root feature", (s, a) => s.CmdCd(a)),
        new("ls", "", "List the sub-features and the tasks of this feature", (s, a) => s.CmdLs(a)),
        new("project", "[<what> …]", "Show the project. new <name> [in <folder>], open <folder>, clone <url> <folder>, settings, rename <name>, remote <url | none>, agent <claude | codex | antigravity>, model <name | default>, effort <level | default>, allow|deny <command>, copy [not] <file> (into each task's folder, for one git ignores), prepare [not] <command> (run in each new one), check [not] <command> (has to pass after each recorded task), plan [<text>] (plan features for it), start [main] (where features start), remove; while adding or planning: describe <text>, suggest, keep|drop <feature>, move <feature> under|before|after <feature>, create [bare], back, cancel", (s, a) => s.CmdProject(a)),
        new("feature", "[new <name> | rename <name> | move <up | down | first | last | before|after <feature>> | role | agent <name | default> | model <name | default> | effort <level | default> | purpose <text | none> | note [[not] <text>] | delete]", "Show the feature, add a sub-feature, rename or delete it, or change its place among those beside it. Its role: who works in it (agent, model, effort; default is as in the feature it is in, or the project), what it is for (purpose), and what they should know (note adds a note, note not takes one away); role opens them all in a dialog", (s, a) => s.CmdFeature(a)),
        new("assign", "[<file or folder/> <feature | none>]", "List the files that belong to this feature, or say which feature a file or folder belongs to", (s, a) => s.CmdAssign(a)),
        new("period", "[all | today | <n>d | <day>[..<day>]]", "Show only the work of some days (the Period slider)", (s, a) => s.CmdPeriod(a)),
        // tasks
        new("task", "[<number | title> | sub <title> | rename <title> | delete]", "Open a task listed by /ls, add a sub-task, rename or delete it", (s, a) => s.CmdTask(a)),
        new("new", "", "Start a new task: your next prompt starts it", (s, a) => s.CmdNew(a)),
        new("plan", "[go | here | cancel | next | move <n> <feature> | open]", "Show the task's plan, or answer it", (s, a) => s.CmdPlan(a)),
        new("handover", "[go | wait | here | open | drop]", "Show the change in another feature this task waits for, or say how it goes on: go makes it now, wait holds it until the edits there are recorded, here has it made in this task's own feature, open goes to its task, drop goes on without it", (s, a) => s.CmdHandOver(a)),
        new("done", "[here | move]", "Mark the task as done: records its edits into the feature. Edits to files that mainly belong to another feature are asked about: here records them with this task, move in that feature", (s, a) => s.CmdDone(a)),
        new("reject", "[<why>]", "Close the task without recording what it changed. It stays in the list with its chat and its edits, to look at; reopen takes it up again", (s, a) => s.CmdReject(a)),
        new("reopen", "", "Mark the task as not done, to give it more prompts; one that was rejected gets its edits back", (s, a) => s.CmdReopen(a)),
        new("stop", "[<number> | all]", "Stop this task's agent, or the command or check that's running; with a number, the work /jobs lists under it; all stops every agent in the project, and its checks", (s, a) => s.CmdStop(a)),
        new("check", "[show | fix | stop]", "Run the project's check commands on this feature with everything recorded in it, as after each task; show says how it went last, fix has the agent make it pass", (s, a) => s.CmdCheck(a)),
        new("discard", "", "Throw away the task's edits not recorded yet, or those in the solution folder (asks first)", (s, a) => s.CmdDiscard(a)),
        new("folder", "[open [<number>] | show]", "Say where the task's files and the solution folder are; open opens that folder, or with a number that of the task /jobs lists under it; show puts this feature's files in the solution folder", (s, a) => s.CmdFolder(a)),
        // files
        new("log", "[file | number]", "List the files the task changed; with a file, its versions", (s, a) => s.CmdLog(a)),
        new("files", "[list | tree]", "Show the changed files as a list, or the whole solution as a tree", (s, a) => s.CmdFiles(a)),
        new("diff", "[file | number]", "Show a file's history and diff in the Changes blade", (s, a) => s.CmdDiff(a)),
        new("version", "[<number> [open]]", "List the picked file's versions, pick one, or open the task that made it", (s, a) => s.CmdVersion(a)),
        new("compare", "[before | <number>]", "Compare the picked version with the one before it, or another one", (s, a) => s.CmdCompare(a)),
        new("diffview", "[inline | side | whole | changes]", "Draw the diff in one column or two, the whole file or just the changes", (s, a) => s.CmdDiffView(a)),
        new("why", "[file | number]", "Say why the picked version of a file changed", (s, a) => s.CmdWhy(a)),
        // shipping
        new("tick", "[feature]", "Tick a feature (and those under it) to publish or release", (s, a) => s.CmdTick(a, true)),
        new("untick", "[feature | all]", "Untick a feature, or all of them", (s, a) => s.CmdTick(a, false)),
        new("share", "", "Let the task's chat go to GitHub with the next push (asks first); without it, chats stay on this computer", (s, a) => s.CmdShare(a)),
        new("push", "", "Push the task's feature, and those it builds on, to GitHub", (s, a) => s.CmdPush(a)),
        new("publish", "", "Publish the ticked features (or this one), each as its own branch", (s, a) => s.CmdPublish(a)),
        new("release", "<name> [on <release>]", "Release the ticked features (or this one) as <name>, on the original code or on an earlier release", (s, a) => s.CmdRelease(a)),
        // answers and the window
        new("yes", "", "Answer yes to the question that's showing", (s, a) => s.CmdAnswer(true)),
        new("no", "", "Answer no to the question that's showing", (s, a) => s.CmdAnswer(false)),
        new("problem", "[fix | dismiss]", "Show the problem bar's message, act on it, or dismiss it", (s, a) => s.CmdProblem(a)),
        new("peek", "<chat | projects | features | tasks | changes>", "Go to a blade (Alt+1–5), opening it if it is folded; chat goes to the prompt", (s, a) => s.CmdPeek(a)),
        new("close", "<features | tasks | changes | file>", "Close a blade, as its × does; file closes the open file", (s, a) => s.CmdClose(a)),
        new("fold", "<chat | projects | features | tasks | changes | files | task-chat>", "Fold a blade or the file column of Changes to a strip, or the chat under the tasks down to its heading", (s, a) => s.CmdFold(a, true)),
        new("unfold", "<chat | projects | features | tasks | changes | files | task-chat>", "Open what /fold folded", (s, a) => s.CmdFold(a, false)),
        new("chat", "<full | partial | strip>", "Give the Chat blade the whole width (the other blades fold), put it back beside them, or fold it", (s, a) => s.CmdChat(a)),
        new("theme", "[light | dark | system]", "Show the window in light or dark colours, or in those of the system", (s, a) => s.CmdTheme(a)),
        new("jobs", "[<number> | open | close | clear | most <n>]", "List all work: what agents are on, what waits and for whom, and what waits for you; with a number, go to it; open shows the list in a drawer and close shuts it; clear drops the ended ones; most says how many agents may work at once", (s, a) => s.CmdJobs(a)),
        new("more", "", "Show more of what happened earlier in this feature or project", (s, a) => s.CmdMore(a)),
        new("clear", "", "Clear the command lines from this place in the chat", (s, a) => s.CmdClear(a)),
    ];

    public static SpaiceCommand? Find(string name) => All.FirstOrDefault(c => c.Name == name);

    /// <summary>"/cd Pages/Banner" → ("cd", "Pages/Banner"). The name is lower case; the rest is trimmed.</summary>
    public static (string Name, string Args) Split(string line)
    {
        var text = line.TrimStart('/');
        var i = text.IndexOfAny([' ', '\t', '\n']);
        return i < 0 ? (text.ToLowerInvariant(), "") : (text[..i].ToLowerInvariant(), text[(i + 1)..].Trim());
    }
}
