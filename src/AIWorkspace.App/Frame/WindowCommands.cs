using AIWorkspace.App.Base;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Frame;

/// <summary>The commands for the window itself.</summary>
[Part]
public sealed class WindowCommands(AppData data, Notices notices, CommandLog log, Blades blades, Navigation go) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(500, "yes", "", "Answer yes to the question that's showing", _ => CmdAnswer(true)),
        new(510, "no", "", "Answer no to the question that's showing", _ => CmdAnswer(false)),
        new(520, "problem", "[fix | dismiss]", "Show the problem bar's message, act on it, or dismiss it", CmdProblem, _ => ["fix", "dismiss"]),
        new(530, "peek", "<chat | projects | features | tasks | changes>", "Go to a blade (Alt+1–5), opening it if it is folded; chat goes to the prompt", CmdPeek, _ => Enum.GetValues<Blade>().Select(b => b.ToString().ToLowerInvariant())),
        new(540, "close", "<features | tasks | changes | file>", "Close a blade, as its × does; file closes the open file", CmdClose, _ => ["features", "tasks", "changes", "file"]),
        new(550, "fold", "<chat | projects | features | tasks | changes | files | task-chat>", "Fold a blade or the file column of Changes to a strip, or the chat under the tasks down to its heading", a => CmdFold(a, true), _ => Foldable),
        new(560, "unfold", "<chat | projects | features | tasks | changes | files | task-chat>", "Open what /fold folded", a => CmdFold(a, false), _ => Foldable),
        new(570, "chat", "<full | partial | strip>", "Give the Chat blade the whole width (the other blades fold), put it back beside them, or fold it", CmdChat, _ => ["full", "partial", "strip"]),
        new(580, "theme", "[light | dark | system]", "Show the window in light or dark colours, or in those of the system", CmdTheme, _ => ["light", "dark", "system"]),
    ];

    private static readonly string[] Foldable = ["chat", "projects", "features", "tasks", "changes", "files", "task-chat"];

    // ---------- answers, problems and blades ----------

    private Task CmdAnswer(bool yes)
    {
        if (notices.Confirm is null) { log.Err("Nothing is waiting for an answer."); return Done; }
        notices.Answer(yes);
        return Done;
    }

    private Task CmdProblem(string args)
    {
        if (notices.Problem is not { } p) { log.Out("No problem is showing."); return Done; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                log.Out(p.Text + (p.ActionLabel is { } l ? $"\n/problem fix: {l} · /problem dismiss" : "\n/problem dismiss"));
                break;
            case "fix" when p.Action is not null: notices.SolveProblem(); break;
            case "fix": log.Err("This one has nothing to do: /problem dismiss."); break;
            case "dismiss": notices.DismissProblem(); break;
            default: log.Err("/problem [fix | dismiss]"); break;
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
    private Task CmdClose(string args)
    {
        // The file, not the blade: the right side of Changes empties and its file column stays.
        if (args.Trim().ToLowerInvariant() is "file" or "context")
        {
            if (data.U.File is null) log.Err("No file is open.");
            else go.SelectFile(null);
            return Done;
        }
        switch (BladeNamed(args))
        {
            case Blade.Features: go.SelectProject(null); break;
            case Blade.Tasks: go.SelectNode(null); break;
            case Blade.Changes: go.SelectTask(null); break;
            case Blade.Projects: log.Err("Projects can't be closed: /fold projects folds it to a strip."); break;
            case Blade.Chat: log.Err("The chat can't be closed: /fold chat folds it to a strip."); break;
            default: log.Err("/close features, tasks, changes or file"); break;
        }
        return Done;
    }

    private Task CmdFold(string args, bool fold)
    {
        // The file column of Changes folds too, to give the diff the width.
        if (args.Trim().Equals("files", StringComparison.OrdinalIgnoreCase)) { blades.SetCollapsed("Files", fold); return Done; }
        // And the chat under the tasks, down to its heading.
        if (args.Trim().ToLowerInvariant() is "task-chat" or "taskchat") { blades.SetCollapsed(Blades.TaskChat, fold); return Done; }
        if (BladeNamed(args) is not { } b) { log.Err($"/{(fold ? "fold" : "unfold")} chat, projects, features, tasks, changes, files or task-chat"); return Done; }
        blades.SetCollapsed(b.ToString(), fold);
        return Done;
    }

    /// <summary>/chat: how much of the window the Chat blade takes.</summary>
    private Task CmdTheme(string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "light": blades.SetTheme("light"); break;
            case "dark": blades.SetTheme("dark"); break;
            case "system": blades.SetTheme(null); break;
            case "": log.Out(data.U.Theme is { } theme ? $"The colours are {theme}. /theme system follows your system's." : $"The colours follow your system's, {(blades.ShowsDark ? "dark" : "light")} now. /theme light or /theme dark keeps to one."); break;
            default: log.Err("/theme light, dark or system"); break;
        }
        return Done;
    }

    private Task CmdChat(string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "full": blades.SetChatFull(true); break;
            case "partial": blades.SetChatFull(false); break;
            case "strip": blades.SetCollapsed("Chat", true); break;
            default: log.Err("/chat full, partial or strip"); break;
        }
        return Done;
    }

    private Task CmdPeek(string args)
    {
        var a = args.Trim();
        var blade = BladeNamed(a);
        if (blade is not { } b) { log.Err("/peek chat, projects, features, tasks or changes"); return Done; }
        blades.ShowBlade(b);
        return Done;
    }
}
