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
        new("cd", "[project:][/path | name | ..]", "Go to a feature (or a project); on its own, the root feature", (s, a) => s.CmdCd(a)),
        new("ls", "", "List the sub-features and the tasks of this feature", (s, a) => s.CmdLs(a)),
        new("task", "<number | title>", "Open a task listed by /ls; on its own, show the open task", (s, a) => s.CmdTask(a)),
        new("new", "", "Start a new task: your next prompt starts it", (s, a) => s.CmdNew(a)),
        new("log", "[file | number]", "List the files the task changed; with a file, its versions", (s, a) => s.CmdLog(a)),
        new("diff", "[file | number]", "Show a file's changes in the Context blade", (s, a) => s.CmdDiff(a)),
        new("why", "[file | number]", "Say why the picked version of a file changed", (s, a) => s.CmdWhy(a)),
        new("done", "", "Mark the task as done: records its edits into the feature", (s, a) => s.CmdDone(a)),
        new("reopen", "", "Mark the task as not done, to give it more prompts", (s, a) => s.CmdReopen(a)),
        new("stop", "", "Stop the agent, or the command that's running", (s, a) => s.CmdStop(a)),
        new("push", "", "Push the task's recordings to the project's GitHub repository", (s, a) => s.CmdPush(a)),
        new("publish", "", "Publish the ticked features (or this one), each as its own branch", (s, a) => s.CmdPublish(a)),
        new("release", "<name>", "Release the ticked features (or this one) as <name>", (s, a) => s.CmdRelease(a)),
        new("plan", "[go | here | cancel | next]", "Show the task's plan, or answer it", (s, a) => s.CmdPlan(a)),
        new("view", "[prompt | blades]", "Switch between the prompt and the blades (Ctrl+.)", (s, a) => s.CmdView(a)),
        new("peek", "<projects | features | tasks | changes | context>", "Slide a blade over the prompt (Alt+1–5); Esc folds it", (s, a) => s.CmdPeek(a)),
        new("clear", "", "Clear the command lines from the stream", (s, a) => s.CmdClear(a)),
    ];

    public static SpaiceCommand? Find(string name) => All.FirstOrDefault(c => c.Name == name);

    /// <summary>"/cd main/Banner" → ("cd", "main/Banner"). The name is lower case; the rest is trimmed.</summary>
    public static (string Name, string Args) Split(string line)
    {
        var text = line.TrimStart('/');
        var i = text.IndexOfAny([' ', '\t', '\n']);
        return i < 0 ? (text.ToLowerInvariant(), "") : (text[..i].ToLowerInvariant(), text[(i + 1)..].Trim());
    }
}
