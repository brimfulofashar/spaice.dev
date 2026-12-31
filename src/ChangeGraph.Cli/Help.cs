using System.Text;
using VersionControl.Storage;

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
            new("cg help [<command>]", "all commands, or one command's: cg help feature, cg help release, ..."),
            new("cg help ai", "a complete guide for AI agents that drive cg: rules, commands, recipes and errors"),
            new("cg clone <address> [<folder>]", "get a repository with all its features: https://..., http://..., user@host:path or a folder. Where nobody has started ChangeGraph yet, " +
                           "'cg init' does. An address with a login uses the one that git or Windows knows, or asks"),
            new("cg init [--from <commit>] [--force]", "start in this git repository: the commit that is checked out, or --from, becomes release r0 and every branch " +
                           "a feature. In a clone where somebody has done this, it starts where they did. In a folder without git it makes the repository. " +
                           "Refused in places that are probably a mistake (a home folder, a folder of projects, a subfolder of a repository); --force: start here anyway"),
        }),
        new("work", "Working", null, new Entry[]
        {
            new("cg status", "the current feature (the branch that is checked out), unrecorded edits per unit, conflicts and unread notices"),
            new("cg record -m <intent> [--author <name>] [--needs \"<user> -> <thing>: <reason>\"]... [--task <task>] [--about <text>] [--by <model>]", "commit everything in the folder to the current feature's branch, and read it as changes: one per edited unit; 'git commit' does as well. " +
                "--needs declares what the code cannot show, such as a table or config key (without '<user> ->' it goes for every edit). It also finishes a merge that waited for you"),
            new("cg discard", "throw away unrecorded edits: files go back to the last recording, new files are deleted. Also takes back a merge, rebase or the like that is not finished"),
            new("cg log [--feature <path>]", "a feature's own changes, grouped by recording (default: the current feature)"),
            new("cg log --symbol <name>", "why something is as it is: every change to a symbol and what is in it, the newest first, with who, why and the first release that has it. " +
                "It looks in every feature and goes by all names the symbol has had: Refund, Order.Refund, or a file"),
            new("cg show <change>", "one change: intent, author, operations and dependencies"),
            new("cg verify [--repair]", "is everything in .git/cg whole, and does it say what git's commits say? Reads all of it, works out every feature and release from its " +
                "changes, and changes nothing; --repair: read what is damaged or missing from the commits again. Exit code 2 when problems are left"),
            new("cg symbols [<file>]", "the units (namespaces, classes, methods, ...) of the current snapshot, with their ids"),
        }),
        new("task", "Why code is as it is",
            "cg keeps the task that code was written for, what was said with a language model on the way, what a recording does for the task, and what a file is for. " +
            "It writes none of that itself: you hand it over, or the model does that writes the code. --by <model> says which one wrote a text. " +
            "'cg push' shares all of it, but a conversation only when you say so.", new Entry[]
        {
            new("cg task new <title> [-m <details>] [--link <address>] [--author <name>]", "something to do; recordings of the current feature are for it from now on. --link: where it is written down, such as an issue or its key"),
            new("cg task list", "all tasks, with how many recordings each has"),
            new("cg task show <task>", "a task with its recordings, what they do for it, the files they changed, and its conversations. <task>: its id, link or title"),
            new("cg task start <task>", "recordings of the current feature are for this one from now on"),
            new("cg task stop", "and for none"),
            new("cg task edit <task> [--title <title>] [-m <details>] [--link <address>] [--author <name>]", "say it differently"),
            new("cg task talk <task> <file> [--name <name>] [--by <model>] [--share] [--author <name>]", "keep a conversation about it; <file>: a text file, or - for what is piped in. The same name again replaces it. It stays on this computer; --share: it goes " +
                "to everyone who can read the repository, with the next push. Look through it for passwords and the like first"),
            new("cg task read <conversation>", "print a conversation"),
            new("cg task share <conversation>", "let it go along with the next push after all. That cannot be taken back"),
            new("cg describe <recording> [-m <text>] [--task <task>] [--by <model>] [--author <name>]", "what a recording does for its task, or which one it is for. 'cg record' takes the same as --about and --task"),
            new("cg purpose [<file>] [-m <text>] [--by <model>] [--missing] [--author <name>]", "what a file is for: say it with -m, read it without. No file: all of them; --missing: those of which nobody has said it"),
        }),
        new("map", "Code map",
            "Works in all 23 languages, with nothing to install and no build. A link is 'sure' when the code says what it " +
            "refers to (declared types, assignments, imports). A 'guess' comes from what callers pass or from the only " +
            "member with that name. Code reached through reflection, names built at run time or macros is not seen.",
            new Entry[]
            {
                new("cg map", "how many symbols and links the code has per language, and the most used symbols"),
                new("cg map <name> [--sure]", "what a symbol uses and what uses it: cg map refund, cg map Order.refund; --sure: leave out guesses"),
                new("cg map --json <file>", "write every symbol and link to a JSON file"),
                new("cg map ... --folder <dir>", "map this folder instead of the repository (no repository needed)"),
                new("cg map ... --all", "take in the files that .gitattributes leaves out of the map. A line 'samples/** -cg-map' there does that for a folder: " +
                    "for examples, test data or copied code that is no part of the program. cg still records them"),
            }),
        new("feature", "Features",
            "A feature is a git branch: /main is main, and /main/Sub1, nested in it, is main+Sub1. Branches that only origin has are features " +
            "too (cg fetch). Features are paths, like folders: Sub1 = a child of the current feature, .. = its parent, /FeatureB = a " +
            "top-level feature, / = the root above them. A path not found under the current feature is looked up from " +
            "the top level, so 'feature switch main' and 'feature switch Feature2/Sub1' work from anywhere.",
            new Entry[]
            {
                new("cg feature list [<path>] [-r] [--all]", "a feature and its children (default: the current one); -r: every level " +
                                                             "below it; --all: the whole tree. '*' marks the current feature"),
                new("cg feature new <path> [--base <release>] [--switch]", "create a feature: Sub1 under the current one, /Name at the " +
                                                                           "top level (on the latest release, or --base: any other); --switch: go to it"),
                new("cg feature switch <path>", "make it the current feature and rewrite the working folder to its files " +
                                                "(record or discard edits first)"),
                new("cg feature rename <path> <new name>", "rename a feature (the last part of its path); its sub-features, the " +
                                                            "current feature and its branch follow"),
                new("cg feature delete <path> [-r] [--force]", "delete a feature and its branch (not the current one or one it sits in); -r: with its " +
                                                               "sub-features; --force: even if that leaves work in no release or other " +
                                                               "feature (cg op undo brings it back)"),
                new("cg feature land [<path>]", "move a nested feature's own changes into its parent (default: the current feature)"),
                new("cg feature rebase [<path>] --onto <release>", "move a top-level feature onto another release"),
                new("cg feature adopt <branch>", "make a feature of a branch that starts before the first release: merges that release into it. Exit code 2 when both changed the same"),
                new("cg feature needs [<path>]", "what its code uses that only other features have, what has changed there since, and which features come along when " +
                                                 "it is released. cg finds the links itself and keeps them with the feature; none of the other code is in its branch"),
                new("cg feature depend <on> [--feature <path>]", "say that it needs another feature, also where its code does not show it: that one comes along with every release that " +
                                                                 "lacks it. Again: it fits what the other one has changed since"),
                new("cg feature undepend <on> [--feature <path>]", "take that back; what its code uses stays linked"),
                new("cg feature export <folder> [--feature <path>]", "write the feature with those it needs into a folder outside the project, to build and try it; edits that are not " +
                                                                     "recorded yet count. The same folder can be written again: only what differs is touched"),
                new("cg feature check [<path> <path>...] [--all]", "do the features work together? (default: all) Combines their recorded changes in memory " +
                                                           "and lists calls that no longer fit (number, names or types of the arguments), uses of what another feature removed or moved, and " +
                                                           "classes that lack what an interface now asks for. Changes nothing; not a build"),
                new("cg feature check --accept <break> -m <reason> [--author <name>]", "one that is none: [b...] behind it is its name. It is listed as accepted until that code changes"),
            }),
        new("deps", "Dependencies",
            "cg works out what a change needs, and can be wrong. What you decide lies on top of that: pull, withdraw, release and check go by it. " +
            "It is about code (a name such as Order.Refund, or a file), so it holds for later edits, too. A \"does not need\" is open again when the lines that " +
            "say the other name change, or the other thing's name, parameters or type.",
            new Entry[]
            {
                new("cg deps <change>", "what a change depends on, and what depends on it"),
                new("cg deps deny <code> <other> -m <reason> [--author <name>]", "<code> does not need <other>, although cg thinks so: it no longer comes along"),
                new("cg deps require <code> <other> -m <reason> [--author <name>]", "<code> needs <other>, although its code does not show it: it comes along from now on"),
                new("cg deps decisions [--all]", "what has been decided, by whom and why, and whether it still holds; --all: with what was replaced or taken back"),
                new("cg deps retract <decision> -m <reason> [--author <name>]", "take a decision back"),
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
        new("remote", "Other repositories",
            "Any git server will do: cg speaks git's own language and does not need git. Push and fetch also carry what cg has worked " +
            "out, so that nobody has to do that again, and what no commit says: changes marked as wrong, their notices, and what features use of each other. " +
            "GitHub and others keep that under refs/cg/data, where git's own clone and fetch do not look.",
            new Entry[]
        {
            new("cg push [<remote>] [--all] [--force]", "push the current feature's branch (--all: every feature and release). <remote>: where the branch goes to, or origin. " +
                "It is refused when others have pushed to the branch: 'cg fetch --merge' first. --force: overwrite what they have"),
            new("cg push [<remote>] --remove <branch>", "remove a branch there"),
            new("cg fetch [<remote>] [--merge] [--all] [--prune]", "get what others have pushed: branches, releases, marks. Your own branches stay as they are; it says which of them have moved on there. " +
                "--merge: bring that into the current feature and those it is in (--all: every feature); exit code 2 when there are conflicts. --prune: forget branches that are gone there"),
            new("cg remote list", "the other repositories this one knows, with their addresses"),
            new("cg remote add <name> <address>", "add one"),
            new("cg remote move <name> <address>", "it has another address now"),
            new("cg remote remove <name>", "forget it; what it has stays there"),
        }),
        new("release", "Releases",
            "A release has everything the one it is built on has, the features you select, and the branches of the features those need, as they are now. " +
            "Name the release to build on: r0, the start, for a fresh release with nothing else; the latest one to add to it; an older one for a hotfix. " +
            "What that release has already stays as it is, unless a selected feature needs something newer, or you select it as well.",
            new Entry[]
        {
            new("cg release trial --on <release> [--features <a,b>] [--changes <id,id>] [--with <release>]",
                "what that release would have: which recordings each feature adds, which features come along and why, what others have pushed to them that you have not taken over (as of the last cg fetch), its conflicts, and what breaks between them. " +
                "Creates nothing. Exit code 2 when there are conflicts"),
            new("cg release create <name> --on <release> [--features <a,b>] [--changes <id,id>] [--with <release>] [--latest] [--allow-conflicts]",
                "create it: a commit with the combined files that follows the release it is built on, and a tag. The branch latest moves to it when it is built on the latest " +
                "release, or with --latest; a hotfix for an older one does not move it. 'cg push --all' shares it"),
            new("... --features <a>@<recording>", "take a feature only up to that recording (see cg log), while its branch goes on: /Banner,/CTA@g9gdm9xtv. It holds for a feature that others need, too: " +
                "what they need of later ones is told, and does not come along"),
            new("... --changes <id,id>", "take these recordings (see cg log) without the rest of their feature, and only what they build on: a fix in a feature that has other new work"),
            new("... --with <release>", "take in what a release beside the line adds to the one it was made on: cg release create r4 --on r3 --with r1.1. Until a release has it, trials warn of it"),
            new("cg release list", "all releases, the newest first: what each is built on, its features (in brackets: those that came along), and which is the latest"),
            new("cg release show <name>", "a release's features with their commits and who needed them, its files and adaptations"),
            new("cg release export <name> <dir>", "write a release's files to a folder"),
        }),
        new("op", "Operation log",
            "Every command that changes the repository is logged, and so is what was done with git in between (as 'git'). Undo, restore and " +
            "revert put branches and tags back as well; other repositories see that when you push.",
            new Entry[]
        {
            new("cg op log", "the last 50 operations, newest first: what 'op undo' steps back through"),
            new("cg op undo", "undo the last operation (undo again to redo it)"),
            new("cg op restore <op>", "put features, releases and the current feature back as they were right after <op>. Everything after it is undone"),
            new("cg op revert <op>", "reverse just that operation and keep everything after it. Usually what you want"),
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
        ["init"] = "", ["clone"] = "", ["shell"] = "", ["help"] = "",
        ["status"] = "work", ["record"] = "work", ["discard"] = "work", ["log"] = "work", ["show"] = "work", ["symbols"] = "work",
        ["pull"] = "changes", ["withdraw"] = "changes", ["revoke"] = "changes", ["supersede"] = "changes", ["notices"] = "changes",
        ["push"] = "remote", ["fetch"] = "remote",
        ["languages"] = "grammar", ["outline"] = "grammar",
    };

    /// <summary>What a command accepts, read from the lines above: each option, whether a value follows it, and how many plain arguments.</summary>
    internal sealed record Accepts(string Command, Dictionary<string, bool> Options, int Arguments);

    /// <summary>The description of the command in <paramref name="words"/>, or null for one that is not described.</summary>
    internal static Accepts? Describe(IReadOnlyList<string> words)
    {
        var all = new List<Accepts>();
        foreach (var e in Sections.SelectMany(s => s.Entries))
        {
            var parts = System.Text.RegularExpressions.Regex.Matches(e.Syntax, "\"[^\"]*\"|<[^>]+>(?:\\.\\.\\.)?|--?[A-Za-z][\\w-]*|[A-Za-z][\\w-]*|[\\[\\]|]").Select(m => m.Value).Skip(1).ToList();
            var name = parts.TakeWhile(p => char.IsLetter(p[0])).ToList();
            var options = new Dictionary<string, bool>(StringComparer.Ordinal);
            var plain = 0;
            for (var i = name.Count; i < parts.Count; i++)
            {
                var p = parts[i];
                if (p[0] == '-') { var value = i + 1 < parts.Count && parts[i + 1][0] is '<' or '"'; options[p] = value; if (value) i++; }
                else if (p[0] == '<') plain += p.EndsWith("...", StringComparison.Ordinal) ? 1000 : 1;
            }
            all.Add(new Accepts(string.Join(' ', name), options, plain));
        }
        var typed = string.Join(' ', words.Take(2));
        var hits = all.Where(a => a.Command == typed).ToList();
        if (hits.Count == 0 && words.Count > 0) hits = all.Where(a => a.Command == words[0]).ToList();
        // "cg feature" and "cg release" alone list.
        if (hits.Count == 0 && words.Count == 1) hits = all.Where(a => a.Command == words[0] + " list").ToList();
        if (hits.Count == 0) return null;
        var merged = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var h in hits) foreach (var (k, v) in h.Options) merged[k] = v;
        foreach (var (shortName, longName) in new[] { ("-m", "--message"), ("-r", "--recursive"), ("-a", "--all") })
        {
            if (merged.TryGetValue(shortName, out var v)) merged[longName] = v;
            else if (merged.TryGetValue(longName, out v)) merged[shortName] = v;
        }
        return new Accepts(hits[0].Command, merged, hits.Max(h => h.Arguments));
    }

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

    /// <summary>The guide for AI agents (docs/changegraph/AGENTS.md, built into cg).</summary>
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
