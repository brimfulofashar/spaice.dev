using System.Text;
using ChangeGraph.Storage;

namespace ChangeGraph.Cli;

/// <summary>
/// The help text: every command with what it does, grouped by the command it belongs to.
/// 'cg help' prints it all, 'cg help &lt;command&gt;' (or 'cg &lt;command&gt; help') one group.
/// </summary>
internal static class Help
{
    private sealed record Entry(string Syntax, string Text);

    private sealed record Section(string Key, string Title, string? Intro, Entry[] Entries);

    private static readonly Section[] Sections =
    {
        new("", "Getting started", null, new Entry[]
        {
            new("cg", "interactive shell: type commands without 'cg'. The prompt shows the current feature, '*' for " +
                      "unrecorded edits and unread notices; 'cd <dir>', '!<command>' (a system command), 'cls' and 'exit' also work"),
            new("cg help [<command>]", "all commands, or one command's: cg help feature, cg help remote, ..."),
            new("cg help ai", "a complete guide for AI agents that drive cg: rules, commands, recipes and errors"),
            new("cg init", "start a repository in this folder: its text files become release r0, and feature /main is " +
                           "created on it. Teammates use 'cg remote clone' instead"),
        }),
        new("work", "Working", null, new Entry[]
        {
            new("cg status", "the current feature, unrecorded edits per unit, conflicts and unread notices"),
            new("cg record -m <intent>", "record the edits in the current feature: one change per edited unit, all sharing the intent"),
            new("cg discard", "throw away unrecorded edits: files go back to the current feature's snapshot"),
            new("cg log [--feature <path>]", "a feature's own changes, grouped by recording (default: the current feature)"),
            new("cg show <change>", "one change: intent, author, operations and dependencies"),
            new("cg deps <change>", "what a change depends on, and what depends on it"),
            new("cg symbols [<file>]", "the units (namespaces, classes, methods, ...) of the current snapshot, with their ids"),
        }),
        new("feature", "Features",
            "Features are paths, like folders: Sub1 = a child of the current feature, .. = its parent, /FeatureB = a " +
            "top-level feature, / = the root above them. A path not found under the current feature is looked up from " +
            "the top level, so 'feature switch main' and 'feature switch Feature2/Sub1' work from anywhere.",
            new Entry[]
            {
                new("cg feature list [<path>] [-r] [--all]", "a feature and its children (default: the current one); -r: every level " +
                                                             "below it; --all: the whole tree. '*' marks the current feature"),
                new("cg feature new <path> [--base <release>] [--switch]", "create a feature: Sub1 under the current one, /Name at the " +
                                                                           "top level (on the latest release, or --base); --switch: go to it"),
                new("cg feature switch <path>", "make it the current feature and rewrite the working folder to its files " +
                                                "(record or discard edits first)"),
                new("cg feature rename <path> <new name>", "rename a feature (the last part of its path); its sub-features, the " +
                                                            "current feature and its published branch follow"),
                new("cg feature delete <path> [-r] [--force]", "delete a feature (not the current one or one it sits in); -r: with its " +
                                                               "sub-features; --force: even if that leaves work in no release or other " +
                                                               "feature (cg op undo brings it back). Its published branch goes at the next push"),
                new("cg feature land [<path>]", "move a nested feature's own changes into its parent (default: the current feature)"),
                new("cg feature rebase [<path>] --onto <release>", "move a top-level feature onto another release"),
                new("cg feature publish [<path>] [--remote <name>] [--branch <b>] [--allow-conflicts]",
                    "write the feature's files to branch cg/<path>/_ on the remote (cg/main/Feature1/_), for CI and pull " +
                    "requests; every 'cg remote push' then keeps it up to date. --branch: publish under another name"),
            }),
        new("changes", "Moving and undoing changes", null, new Entry[]
        {
            new("cg pull <from> --symbol <name> [--into <path>] [--dry-run]",
                "bring one symbol's changes from another feature, plus only what they need; --dry-run: show what would come"),
            new("cg pull <from> --change <id> [--change <id>...] [--into <path>] [--dry-run]",
                "bring specific changes (and what they depend on) from another feature"),
            new("cg withdraw <change|group> [--from <path>] [-m <reason>] [--with-dependents]",
                "remove a change from one feature; features that pulled it keep it, and one becomes its owner"),
            new("cg revoke <change> -m <reason>", "mark a change as wrong: every feature holding it gets a notice; nothing is removed"),
            new("cg supersede <old> --by <new> -m <reason>", "point every feature holding <old> to the fix <new>"),
            new("cg notices [--feature <path>] [--ack]", "a feature's notices (changed under you, revoked, superseded); --ack: mark them read"),
        }),
        new("release", "Releases", null, new Entry[]
        {
            new("cg release trial --features <a,b> [--base <release>]",
                "what a release of these features would contain, and its conflicts, without creating it"),
            new("cg release create <name> --features <a,b> [--base <release>] [--allow-conflicts] [--publish [--remote <name>] [--branch <b>]]",
                "create a release: the base (default: the latest release) plus the features; --publish: publish it too, as below"),
            new("cg release list", "all releases: base, number of changes, snapshot hash, features"),
            new("cg release show <name>", "a release's features, files and adaptations"),
            new("cg release export <name> <dir>", "write a release's files to a folder"),
            new("cg release publish <name> [--remote <name>] [--branch <b>] [--force]",
                "put the release's code on the remote: one commit on main (or --branch) with exactly its files, tagged <name>. " +
                "Refused while that branch has commits not from ChangeGraph (see 'cg remote import'); --force publishes anyway"),
        }),
        new("remote", "Sharing through git",
            "A remote is any git URL: a GitHub repository, or a bare repository in a shared folder. ChangeGraph keeps its " +
            "data on the remote's cg-data branch (no history in common with main, so GitHub cannot open a pull request " +
            "from it into main) and the code of published releases on main.",
            new Entry[]
            {
                new("cg remote add <name> <url>", "connect this repository to a git remote (usually named origin)"),
                new("cg remote list", "remotes, when each was last synced, and the cg/ branches you publish there"),
                new("cg remote remove <name>", "forget a remote; nothing on the remote changes"),
                new("cg remote clone <url> [<dir>] [--name <name>]",
                    "start from a remote's shared data (teammates do this instead of init); the remote is named origin unless --name"),
                new("cg remote fetch [<name>]", "get teammates' changes, features and releases, and merge them into yours"),
                new("cg remote push [<name>]", "fetch, then send yours to the remote's cg-data branch. This shares ChangeGraph's data, not " +
                                               "readable code: use 'cg release publish' for that"),
                new("cg remote import <branch|tag|commit> --into <path> [--remote <name>]",
                    "turn git commits made outside cg (e.g. on origin/main) into recorded changes, one recording per commit"),
            }),
        new("op", "Operation log",
            "Every command that changes the repository is logged. 'cg remote push' also shares the log on cg-data, with the " +
            "states it records, so the team sees what everyone did, and on another computer (after 'cg remote clone') you can " +
            "still restore or revert your own operations. Undo, restore and revert change only this repository; a later " +
            "push shares the result like any other edit.",
            new Entry[]
        {
            new("cg op log", "this computer's last 50 operations, newest first: what 'op undo' steps back through"),
            new("cg op log --user <name> [--all]", "everything that person did, from any computer, as shared through the remote " +
                                                   "(fetch first); --all: not just the last 50"),
            new("cg op log --team [--user <name>] [--all]", "what everyone did that changed features, releases or status (no " +
                                                            "switches, fetches or pushes)"),
            new("cg op undo", "undo this computer's last operation (undo again to redo it)"),
            new("cg op restore <op>", "put features, releases and the current feature back as they were right after <op>, from " +
                                      "this computer's log or the remote's. Everything after it is undone, teammates' work included"),
            new("cg op revert <op>", "reverse just that operation and keep everything after it, from this computer's log or the " +
                                     "remote's. Usually what you want"),
        }),
        new("grammar", "Languages and grammars", null, new Entry[]
        {
            new("cg languages", "supported languages, their file extensions, and whether their grammar loads"),
            new("cg outline <file> [--trace|--tokens|--time]", "how a file splits into units (no repository needed); --trace: " +
                                                               "units and skipped code; --tokens: the tokens; --time: timings"),
            new("cg grammar check [<language>...]", "load the grammars and report errors and warnings"),
            new("cg grammar export [<dir>]", "write the built-in grammars to <dir> (default ./grammars), to change them or add languages"),
        }),
    };

    // Commands that are not a section's key, and the section they are in.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["init"] = "", ["shell"] = "", ["help"] = "",
        ["status"] = "work", ["record"] = "work", ["discard"] = "work", ["log"] = "work", ["show"] = "work", ["deps"] = "work", ["symbols"] = "work",
        ["pull"] = "changes", ["withdraw"] = "changes", ["revoke"] = "changes", ["supersede"] = "changes", ["notices"] = "changes",
        ["languages"] = "grammar", ["outline"] = "grammar",
    };

    private const int Column = 46;
    private const int Width = 110;

    public static string All()
    {
        var sb = new StringBuilder("cg - change-graph version control (prototype)\n");
        foreach (var s in Sections) Write(sb, s, null);
        sb.Append("\nIds accept unique prefixes; a recording's group id selects all its changes.\n");
        return sb.ToString();
    }

    /// <summary>Help for one command: its whole group, or just the matching lines for a command inside a group.</summary>
    public static string For(string command)
    {
        var key = command.Trim().ToLowerInvariant();
        if (key is "ai" or "agent" or "agents") return AiGuide();
        var section = Sections.FirstOrDefault(s => s.Key == key);
        var sb = new StringBuilder();
        if (section != null) { Write(sb, section, null); return sb.ToString().TrimStart('\n'); }
        if (Aliases.TryGetValue(key, out var inSection))
        {
            Write(sb, Sections.First(s => s.Key == inSection), "cg " + key);
            return sb.ToString().TrimStart('\n');
        }
        throw new CgException($"No help for '{command}'. Run 'cg help' for all commands.");
    }

    /// <summary>The guide for AI agents (docs/ai/AGENTS.md, built into cg).</summary>
    public static string AiGuide()
    {
        using var stream = typeof(Help).Assembly.GetManifestResourceStream("ai-guide.md")
                           ?? throw new CgException("The AI guide is not built into this cg");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>The error for a missing or unknown subcommand: what the command can do.</summary>
    public static CgException Usage(string command, string? given)
        => new((given == null ? $"'cg {command}' needs a subcommand:" : $"'cg {command} {given}' is not a command:") + "\n" + For(command).TrimEnd());

    private static void Write(StringBuilder sb, Section s, string? only)
    {
        sb.Append('\n').Append(s.Title).Append('\n');
        if (s.Intro != null && only == null)
        {
            foreach (var line in Wrap(s.Intro, Width - 2)) sb.Append("  ").Append(line).Append('\n');
            sb.Append('\n');
        }
        foreach (var e in s.Entries)
        {
            if (only != null && e.Syntax != only && !e.Syntax.StartsWith(only + " ", StringComparison.Ordinal)) continue;
            var text = Wrap(e.Text, Width - Column);
            if (e.Syntax.Length + 2 < Column)
            {
                sb.Append("  ").Append(e.Syntax.PadRight(Column - 2)).Append(text[0]).Append('\n');
                foreach (var line in text.Skip(1)) sb.Append(new string(' ', Column)).Append(line).Append('\n');
            }
            else
            {
                sb.Append("  ").Append(e.Syntax).Append('\n');
                foreach (var line in text) sb.Append(new string(' ', Column)).Append(line).Append('\n');
            }
        }
    }

    private static List<string> Wrap(string text, int width)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width) { lines.Add(line.ToString()); line.Clear(); }
            if (line.Length > 0) line.Append(' ');
            line.Append(word);
        }
        if (line.Length > 0) lines.Add(line.ToString());
        return lines;
    }
}
