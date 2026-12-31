using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Resolve;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace ChangeGraph.Cli;

public static partial class Program
{

    public static int Main(string[] args)
    {
        RepoStore.Progress = text => Console.Error.WriteLine(text);
        if (args.Length == 0 || args[0] == "shell") return Shell();
        try
        {
            return Run(args, Directory.GetCurrentDirectory(), Console.Out);
        }
        catch (CgException e)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return 1;
        }
    }

    // ---- interactive shell -----------------------------------------------------------------

    /// <summary>
    /// A read-eval loop: type cg commands without leaving the program. The prompt shows the
    /// current feature, '*' when there are unrecorded edits, and unread notices.
    /// </summary>
    private static int Shell()
    {
        Console.WriteLine("cg shell: type commands without 'cg' (e.g. feature list, feature switch Sub1, feature switch .., record -m \"why\").");
        Console.WriteLine("  help [<command>]  lists commands   cd <dir>  changes the disk folder   !<cmd>  runs a system command   cls  clears the screen   exit  quits");
        while (true)
        {
            WritePrompt();
            var line = Console.ReadLine();
            if (line == null) { Console.WriteLine(); return 0; }
            line = line.Trim();
            if (line.Length == 0) continue;
            if (line is "exit" or "quit") return 0;
            if (line is "cls" or "clear") { ClearScreen(); continue; }
            if (line.StartsWith('!')) { RunSystem(line[1..].Trim()); continue; }

            var args = Tokenize(line);
            if (args.Count > 0 && args[0] == "cg") args.RemoveAt(0);
            if (args.Count == 0 || args[0] == "shell") continue;
            if (args[0] == "cd")
            {
                var target = args.Count > 1 ? args[1] : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                try { Directory.SetCurrentDirectory(Path.GetFullPath(target)); }
                catch (Exception e) { Console.Error.WriteLine("error: " + e.Message); }
                continue;
            }
            try
            {
                Run(args.ToArray(), Directory.GetCurrentDirectory(), Console.Out);
            }
            catch (CgException e)
            {
                Console.Error.WriteLine("error: " + e.Message);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"error ({e.GetType().Name}): {e.Message}");
            }
        }
    }

    /// <summary>Clears the terminal and its scrollback (cls on Windows, clear elsewhere).</summary>
    private static void ClearScreen()
    {
        if (Console.IsOutputRedirected) return; // nothing to clear in a file or pipe
        try
        {
            Console.Clear(); // screen and scrollback, like cls / clear
        }
        catch (IOException)
        {
            // Not a console (output redirected, or an IDE pane): ANSI clear screen, scrollback, home.
            Console.Write("\x1b[2J\x1b[3J\x1b[H");
        }
    }

    private static void WritePrompt()
    {
        string? feature = null;
        var dirty = false;
        var notices = 0;
        try
        {
            if (Repository.FindRoot(Directory.GetCurrentDirectory()) != null)
            {
                var repo = Repository.Open(Directory.GetCurrentDirectory());
                Notes(repo);
                feature = repo.Head;
                notices = repo.Store.GetFeature(feature).Notices.Count(n => !n.Read);
                if (Environment.GetEnvironmentVariable("CG_PROMPT_FAST") != "1")
                    dirty = repo.DirtyFiles().Count > 0;
                repo.Store.Close();
            }
        }
        catch
        {
            // A prompt must never fail; show the plain form.
        }

        var color = Console.ForegroundColor;
        Console.Write("cg ");
        if (feature != null)
        {
            Console.Write("[");
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Write("/" + feature);
            if (dirty) { Console.ForegroundColor = ConsoleColor.Yellow; Console.Write("*"); }
            Console.ForegroundColor = color;
            Console.Write("]");
            if (notices > 0)
            {
                Console.ForegroundColor = ConsoleColor.Magenta;
                Console.Write($" {notices} notice{(notices == 1 ? "" : "s")}");
                Console.ForegroundColor = color;
            }
            Console.Write(" ");
        }
        Console.Write(Path.GetFileName(Directory.GetCurrentDirectory().TrimEnd(Path.DirectorySeparatorChar)) + "> ");
    }

    private static void RunSystem(string command)
    {
        if (command.Length == 0) return;
        var psi = OperatingSystem.IsWindows()
            ? new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c " + command)
            : new System.Diagnostics.ProcessStartInfo("/bin/sh", new[] { "-c", command });
        psi.UseShellExecute = false;
        try
        {
            using var p = System.Diagnostics.Process.Start(psi);
            p?.WaitForExit();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("error: " + e.Message);
        }
    }

    /// <summary>Splits a command line into arguments, honouring "double" and 'single' quotes.</summary>
    public static List<string> Tokenize(string line)
    {
        var args = new List<string>();
        var current = new System.Text.StringBuilder();
        var inToken = false;
        char quote = '\0';
        foreach (var ch in line)
        {
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else current.Append(ch);
            }
            else if (ch is '"' or '\'') { quote = ch; inToken = true; }
            else if (char.IsWhiteSpace(ch))
            {
                if (inToken) { args.Add(current.ToString()); current.Clear(); inToken = false; }
            }
            else { current.Append(ch); inToken = true; }
        }
        if (inToken) args.Add(current.ToString());
        return args;
    }

    public static int Run(string[] argv, string cwd, TextWriter o)
    {
        var a = new Args(argv);
        var cmd = a.Positional(0);
        if (cmd != null && argv.Any(x => x is "-h" or "--help")) { o.Write(Help.For(cmd)); return 0; }
        a.Check();
        switch (cmd)
        {
            case null or "help" or "-h" or "--help" or "?":
                o.Write(a.Positional(1) is { } topic ? Help.For(topic) : Help.All());
                return 0;
            case "init": return Init(cwd, a.Flag("--force"), a.Option("--from"), o);
            case "clone": return Clone(cwd, a.Required(1, "address"), a.Positional(2), o);
            case "outline":
            {
                // Works outside a repository: shows how a file splits into units (for writing specs).
                var path = a.Required(1, "file");
                var lang = LanguageRegistry.Default.ForPath(path);
                try { if (lang is { HasGrammar: true }) _ = lang.Grammar; }
                catch (VersionControl.Syntax.Grammar.EbnfException e) { throw new CgException("grammar error: " + e.Message); }
                if (a.Flag("--tokens") && lang is { HasGrammar: true })
                {
                    foreach (var line in lang.Template != null ? VersionControl.Syntax.Markup.MarkupOutline.Describe(path, File.ReadAllText(path), lang) : VersionControl.Syntax.Grammar.GrammarOutline.DescribeTokens(File.ReadAllText(path), lang.Grammar))
                        o.WriteLine(line);
                    return 0;
                }
                if (a.Flag("--trace"))
                {
                    VersionControl.Syntax.Grammar.GrammarOutline.Trace = line => o.WriteLine("  | " + line);
                }
                var load = System.Diagnostics.Stopwatch.StartNew();
                if (lang is { HasGrammar: true }) _ = lang.Grammar;
                load.Stop();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var parsed = UnitExtractor.Parse(Path.GetFileName(path), File.ReadAllText(path), LanguageRegistry.Default);
                o.WriteLine($"{path}  [{parsed.Language?.Name ?? "text"}]{(parsed.HasSyntaxErrors ? "  (unbalanced blocks)" : "")}");
                void Walk(ParsedUnit u, int depth)
                {
                    foreach (var c in u.Children)
                    {
                        o.WriteLine($"{new string(' ', depth * 2)}{c.Kind} {c.Name}  {c.StartLine + 1}-{c.EndLine + 1}");
                        Walk(c, depth + 1);
                    }
                }
                sw.Stop();
                VersionControl.Syntax.Grammar.GrammarOutline.Trace = null;
                Walk(parsed.Root, 1);
                if (a.Flag("--time")) o.WriteLine($"  ({parsed.Lines.Count} lines in {sw.Elapsed.TotalMilliseconds:F1} ms; grammar loaded in {load.Elapsed.TotalMilliseconds:F1} ms)");
                return 0;
            }
            case "map": return Map(a, cwd, o);
            case "grammar":
            {
                // cg grammar export [<dir>]: writes the built-in grammars out, to customise them.
                if (a.Positional(1) == "export")
                {
                    var dir = Path.GetFullPath(Path.Combine(cwd, a.Positional(2) ?? "grammars"));
                    var n = GrammarSource.ExportBuiltIn(dir);
                    o.WriteLine($"Wrote {n} file(s) to {dir}.");
                    o.WriteLine("cg uses them instead of its built-in grammars when they are in a 'grammars' folder next to cg, " +
                                "or when CG_GRAMMAR_DIR names their folder.");
                    return 0;
                }
                if (a.Positional(1) is "help" or "-h" or "--help") { o.Write(Help.For("grammar")); return 0; }
                if (a.Positional(1) is not ("check" or null)) throw Help.Usage("grammar", a.Positional(1));
                // cg grammar check [<language>...]: loads grammars and reports problems.
                o.WriteLine($"Grammars: {LanguageRegistry.DefaultSourceDescription}");
                var names = new List<string>();
                for (var i = 2; a.Positional(i) is { } nm; i++) names.Add(nm);
                var langs = LanguageRegistry.Default.All.Where(l => names.Count == 0 || names.Contains(l.Name)).OrderBy(l => l.Name).ToList();
                var failures = 0;
                foreach (var l in langs)
                {
                    if (!l.HasGrammar) { o.WriteLine($"{l.Name,-12} no outline.ebnf"); continue; }
                    try
                    {
                        var g = l.Grammar;
                        o.WriteLine($"{l.Name,-12} ok: {g.Source.Syntax.Count()} syntax and {g.Source.Tokens.Count()} token productions, units: {string.Join(", ", g.UnitKinds.OrderBy(k => k))}");
                        foreach (var w in g.Warnings) o.WriteLine($"{"",-12}   warning: {w}");
                    }
                    catch (Exception e)
                    {
                        failures++;
                        o.WriteLine($"{l.Name,-12} ERROR {e.Message}");
                    }
                }
                return failures == 0 ? 0 : 1;
            }
            case "languages":
            {
                foreach (var l in LanguageRegistry.Default.All)
                {
                    var ok = LanguageRegistry.Default.IsAvailable(l);
                    var state = ok ? "ok" : $"outline grammar missing or invalid: {l.GrammarPath} (cg grammar check {l.Name})";
                    o.WriteLine($"{l.Name,-12} {string.Join(" ", l.Spec.Extensions),-22} {state}");
                }
                return 0;
            }
        }

        if (cmd == "push") return Push(cwd, a.Positional(1), a.Flag("--all"), a.Flag("--force"), a.Option("--remove"), o);
        if (cmd == "fetch") return Fetch(cwd, a.Positional(1), a.Flag("--merge"), a.Flag("--all"), a.Flag("--prune"), o);
        if (cmd == "remote") return Remote(cwd, a, o);
        if (cmd == "verify") return Verify(cwd, a.Flag("--repair"), o); // has to work when opening does not

        var repoAt = Repository.Open(cwd);
        try { return Run(cmd, repoAt, a, cwd, o); }
        finally
        {
            Notes(repoAt);
            repoAt.Store.Close(); // in the shell the program goes on
        }
    }

    /// <summary>cg verify: exit code 2 when something is wrong and was not put right.</summary>
    private static int Verify(string cwd, bool repair, TextWriter o)
    {
        var r = Repository.Verify(cwd, repair);
        o.WriteLine($"Looked at {r.Checked}.");
        foreach (var x in r.Repaired) o.WriteLine($"  repaired: {x}");
        foreach (var x in r.Problems) o.WriteLine($"  problem: {x}");
        foreach (var x in r.Remarks) o.WriteLine($"  note: {x}");
        if (r.Problems.Count == 0) { o.WriteLine(r.Repaired.Count > 0 ? "Everything is in order now." : "Everything is in order."); return 0; }
        o.WriteLine(repair ? $"{r.Problems.Count} problem(s) are left that cg cannot put right. What git's commits do not say, only a backup of .git/cg can bring back."
            : $"{r.Problems.Count} problem(s). 'cg verify --repair' looks for good copies of what is damaged or missing and puts right what it can.");
        return 2;
    }

    private static void Notes(Repository repo)
    {
        foreach (var n in repo.Notes) Console.Error.WriteLine("note: " + n);
        repo.Notes.Clear();
    }

    private static int Run(string? cmd, Repository repoAt, Args a, string cwd, TextWriter o)
    {
        switch (cmd)
        {
            case "status": return Status(repoAt, o);
            case "record":
            {
                var msg = a.Option("-m", "--message") ?? throw new CgException("record needs -m <intent>");
                var r = repoAt.Record(msg, a.Option("--author"), a.Options("--needs"), a.Option("--about"), a.Option("--task"), a.Option("--by"));
                if (r.Finished != null) o.WriteLine($"The {r.Finished} is finished.");
                if (r.Changes.Count == 0) { if (r.Finished == null) o.WriteLine("Nothing to record."); return 0; }
                o.WriteLine($"Recorded {r.Changes.Count} change(s) in group {Ids.Short(r.Changes[0].Group)} on '{repoAt.Head}':");
                foreach (var c in r.Changes) o.WriteLine($"  {Ids.Short(c.Id)}  {c.Summary}{DepNote(c)}");
                if (repoAt.Descriptions().GetValueOrDefault(r.Changes[^1].Group)?.Task is { } of) o.WriteLine($"  for task {Ids.Short(of)}  \"{repoAt.Tasks().GetValueOrDefault(of)?.Title}\"");
                foreach (var n in r.Notified) o.WriteLine($"  notified {n}");
                foreach (var l in r.Linked) o.WriteLine($"  link: {l}");
                foreach (var d in r.Doubts) o.WriteLine($"  not certain: {d}");
                foreach (var s in r.Stale) o.WriteLine($"  check: {s}");
                foreach (var b in r.Clashes) o.WriteLine($"  breaks together: {b}");
                if (r.Warning != null) o.WriteLine($"  warning: {r.Warning}");
                foreach (var d in r.Drift) o.WriteLine($"  warning: snapshot differs from disk for {d}");
                repoAt.Git.Tidy();
                return 0;
            }
            case "discard":
                repoAt.Discard();
                o.WriteLine($"Working directory reset to '{repoAt.Git.HeadBranch ?? repoAt.Head}'.");
                return 0;
            case "log" when a.Option("--symbol") is { } symbol: return History(repoAt, symbol, a.Option("--feature"), o);
            case "log":
            {
                var name = a.Option("--feature") is { } fl ? repoAt.ResolveFeaturePath(fl) : repoAt.Head;
                return Log(repoAt, name, o);
            }
            case "task": return Tasks(repoAt, a, cwd, o);
            case "describe":
            {
                var n = repoAt.Describe(a.Required(1, "recording"), a.Option("-m", "--message"), a.Option("--task"), a.Option("--by"), a.Option("--author"));
                o.WriteLine($"Said about {Ids.Short(n.Group!)}.");
                About(repoAt, n, "  ", o, whole: true);
                return 0;
            }
            case "purpose": return Purpose(repoAt, a, o);
            case "show": return Show(repoAt, a.Required(1, "change"), o);
            case "deps":
                return a.Positional(1) switch
                {
                    "deny" => Decide(repoAt.Deny(a.Required(2, "code"), a.Required(3, "what it does not need"), a.Option("-m", "--message"), a.Option("--author")), o),
                    "require" => Decide(repoAt.Require(a.Required(2, "code"), a.Required(3, "what it needs"), a.Option("-m", "--message"), a.Option("--author")), o),
                    "retract" => Decide(repoAt.TakeBack(a.Required(2, "decision"), a.Option("-m", "--message"), a.Option("--author")), o),
                    "decisions" => Decisions(repoAt, a.Flag("--all"), o),
                    _ => Deps(repoAt, a.Required(1, "change"), o),
                };
            case "symbols": return Symbols(repoAt, a.Positional(1), o);
            case "feature": return Feature(repoAt, a, o);
            case "pull": return Pull(repoAt, a, o);
            case "withdraw":
            {
                var r = repoAt.Withdraw(a.Required(1, "change"), a.Option("--from"), a.Option("-m", "--message"), a.Flag("--with-dependents"));
                o.WriteLine($"Withdrew {r.Removed.Count} change(s) from '{a.Option("--from") ?? repoAt.Head}'.");
                foreach (var c in r.StillCarriedBy) o.WriteLine($"  still carried by '{c}' (unaffected)");
                foreach (var n in r.NewOwners) o.WriteLine($"  ownership: {n}");
                return 0;
            }
            case "revoke":
            {
                var r = repoAt.Revoke(a.Required(1, "change"), a.Option("-m", "--message") ?? throw new CgException("revoke needs -m <reason>"));
                o.WriteLine("Revoked.");
                foreach (var f in r.Notified) o.WriteLine($"  notified '{f}'");
                foreach (var rel in r.InReleases) o.WriteLine($"  note: release {rel} contains it");
                return 0;
            }
            case "supersede":
            {
                var notified = repoAt.Supersede(a.Required(1, "old change"), a.Option("--by") ?? throw new CgException("supersede needs --by <change>"),
                    a.Option("-m", "--message") ?? "");
                o.WriteLine("Superseded." + (notified.Count > 0 ? " Notified: " + string.Join(", ", notified) : ""));
                return 0;
            }
            case "notices":
            {
                var list = repoAt.Notices(a.Option("--feature"), a.Flag("--ack"));
                if (list.Count == 0) o.WriteLine("No unread notices.");
                foreach (var n in list) o.WriteLine($"[{n.Kind}] {n.Message}");
                return 0;
            }
            case "release": return Release(repoAt, a, o);
            case "op": return Op(repoAt, a, o);
            default:
                throw new CgException($"Unknown command '{cmd}'. Run 'cg help'.");
        }
    }

    private static string DepNote(Change c)
    {
        const int shown = 4;
        if (c.Deps.Count == 0) return "";
        // What was declared was typed for this recording, so it is always confirmed.
        var first = c.Deps.Where(d => d.Basis == DependencyBasis.Declared).Concat(c.Deps.Where(d => d.Basis != DependencyBasis.Declared)).Take(shown).ToList();
        return "   <- " + string.Join(", ", first.Select(d => $"{Ids.Short(d.On)} ({d.Reason})")) + (c.Deps.Count > shown ? $" and {c.Deps.Count - shown} more" : "");
    }

    private static int Status(Repository repo, TextWriter o)
    {
        var s = repo.Status();
        o.WriteLine($"On feature '/{s.Feature}' ({s.Base})");
        if (s.Pending.Count == 0) o.WriteLine("No unrecorded edits.");
        else
        {
            o.WriteLine("Unrecorded edits:");
            foreach (var c in s.Pending) o.WriteLine($"  {c.Summary}");
        }
        foreach (var c in s.Conflicts) o.WriteLine($"Conflict in {c.Path} {c.Name}: {Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)} (edit and record to resolve)");
        foreach (var d in repo.KnownNeeds())
            o.WriteLine($"Needs '/{d.Need.On}'" + (d.Missing ? ", which no longer exists" : d.Gone.Count > 0 ? $", which no longer has {d.Gone[0].ToName}: cg feature needs" : d.Changed.Count > 0 ? $", which has changed {d.Changed[0].Link.ToName} since: cg feature needs" : ""));
        if (repo.CurrentTask is { } task && repo.Tasks().TryGetValue(task, out var t)) o.WriteLine($"Task {Ids.Short(task)}: {t.Title}");
        if (s.UnreadNotices > 0) o.WriteLine($"{s.UnreadNotices} unread notice(s): cg notices");
        return 0;
    }

    private static int Log(Repository repo, string feature, TextWriter o)
    {
        var f = repo.Store.GetFeature(feature);
        var status = repo.Store.GetStatus();
        o.WriteLine($"Feature '{f.Name}' ({repo.BaseLabel(f)}): {f.Changes.Count} change(s) of its own");
        var said = repo.Descriptions();
        var tasks = said.Count > 0 ? repo.Tasks() : [];
        foreach (var group in f.Changes.Select(repo.Store.GetChange).GroupBy(c => c.Group))
        {
            var first = group.First();
            o.WriteLine($"* {Ids.Short(first.Group)}  {first.Time:yyyy-MM-dd HH:mm}  {first.Author}  \"{first.Intent}\"" +
                        (first.Origin != f.Name ? $"  [from {first.Origin}]" : ""));
            if (said.TryGetValue(first.Group, out var about)) About(repo, about, "    ", o, tasks: tasks);
            foreach (var c in group) o.WriteLine($"    {Ids.Short(c.Id)}  {c.Summary}{Flag(status, c.Id)}");
        }
        foreach (var p in f.Pulls)
            o.WriteLine($"  pulled {p.Changes.Count} change(s) from '{p.From}'" + (p.Symbol != null ? $" for '{p.Symbol}'" : ""));
        return 0;
    }

    private static int History(Repository repo, string symbol, string? feature, TextWriter o)
    {
        feature = feature != null ? repo.ResolveFeaturePath(feature) : repo.Head;
        var status = repo.Store.GetStatus();
        foreach (var h in repo.History(symbol, feature))
        {
            o.WriteLine((h.Kind == "file" ? h.Path : $"{h.Kind} {h.Name}".TrimStart() + (h.Path.Length > 0 ? $"  ({h.Path})" : "")) + (h.In == "" ? ", which is gone" : h.In != null ? $", which only '/{h.In}' has" : ""));
            foreach (var group in h.Changes.GroupBy(c => (c.Change.Group, c.Release, Features: string.Join(' ', c.Features), c.Here)))
            {
                var c = group.First();
                var start = c.Change.Origin == "(import)";
                var where = c.Release != null ? "in " + c.Release : "not released, in " + string.Join(", ", c.Features.Take(4).Select(f => "/" + f)) + (c.Features.Count > 4 ? ", ..." : "");
                o.WriteLine(start ? $"* there from the start  [{where}]" : $"* {c.Change.Time:yyyy-MM-dd HH:mm}  {c.Change.Author}  \"{c.Change.Intent.Split('\n')[0]}\"  [{where}{(c.Here ? "" : $"; not in /{feature}")}]");
                if (!start) foreach (var x in group) o.WriteLine($"    {Ids.Short(x.Change.Id)}  {x.Change.Summary}{Flag(status, x.Change.Id)}");
            }
            if (h.Left > 0) o.WriteLine($"  {h.Left} more change(s) to it are in no feature or release any more");
        }
        return 0;
    }

    /// <summary>What people have said about a change.</summary>
    private static string Flag(StatusTable status, string change)
        => status.Changes.GetValueOrDefault(change) is not { } st ? "" : st.State switch
        {
            ChangeState.Revoked => $"  REVOKED: {st.Reason}",
            ChangeState.Superseded => $"  superseded by {Ids.Short(st.SupersededBy ?? "")}",
            _ => st.Owner != null ? $"  owner: {st.Owner}" : "",
        };

    private static int Show(Repository repo, string id, TextWriter o)
    {
        foreach (var cid in repo.Store.ResolveChanges(id))
        {
            var c = repo.Store.GetChange(cid);
            o.WriteLine($"change {c.Id}  group {c.Group}  origin {c.Origin}");
            o.WriteLine(c.Origin == "(import)" ? $"  from the start  {c.Author}" : $"  {c.Time:u}  {c.Author}");
            o.WriteLine($"  intent:  {c.Intent}");
            o.WriteLine($"  summary: {c.Summary}");
            if (repo.Descriptions().TryGetValue(c.Group, out var about)) About(repo, about, "  ", o, whole: true);
            foreach (var op in c.Ops)
                o.WriteLine($"  op {op.Kind}{(op.Placement ? " (placement)" : "")} unit {Ids.Short(op.Unit)} {op.Name ?? op.Path}".TrimEnd());
            foreach (var d in c.Deps) o.WriteLine($"  needs {Ids.Short(d.On)}  {d.Reason}");
            if (c.References.Count > 0) o.WriteLine($"  uses: {string.Join(", ", c.References)}");
            foreach (var d in c.Declared ?? new()) o.WriteLine($"  declared: needs {d.Name}{(d.Reason.Length > 0 ? $", {d.Reason}" : "")}");
            if (c.Resolves != null) o.WriteLine($"  resolves conflict {string.Join(" vs ", c.Resolves.Select(Ids.Short))}");
        }
        return 0;
    }

    private static int Decide(Decided d, TextWriter o)
    {
        o.WriteLine($"{Ids.Short(d.Decision.Id)}  {Repository.Say(d.Decision)}: {d.Decision.Reason}");
        foreach (var old in d.Replaced.Where(_ => d.Decision.Kind != DecisionKind.TakenBack)) o.WriteLine($"  instead of {Ids.Short(old.Id)}  {Repository.Say(old)}: {old.Reason}  ({old.Author})");
        if (d.Note != null) o.WriteLine($"  note: {d.Note}");
        o.WriteLine("  others get to know with your next 'cg push'");
        return 0;
    }

    private static int Decisions(Repository repo, bool all, TextWriter o)
    {
        var list = repo.Decisions(all);
        if (list.Count == 0) { o.WriteLine("Nothing has been decided."); return 0; }
        foreach (var (d, state) in list)
        {
            o.WriteLine($"{Ids.Short(d.Id)}  {Repository.Say(d)}: {d.Reason}");
            o.WriteLine($"           {d.Author}, {d.Time.ToLocalTime():yyyy-MM-dd HH:mm}{(state != null ? "  - " + state : "")}");
        }
        return 0;
    }

    private static int Deps(Repository repo, string id, TextWriter o)
    {
        var cid = repo.Store.ResolveChanges(id).Single();
        var c = repo.Store.GetChange(cid);
        o.WriteLine($"{Ids.Short(cid)} {c.Summary}");
        o.WriteLine("depends on:");
        var (left, required) = repo.DecidedAbout(c);
        foreach (var d in c.Deps)
            o.WriteLine($"  {Ids.Short(d.On)}  {(repo.Store.HasChange(d.On) ? repo.Store.GetChange(d.On).Summary : "(not here)")}  ({d.Reason})" + (left.TryGetValue(d.On, out var by) ? $"  - not needed, {by.Author} decided: {by.Reason}  [{Ids.Short(by.Id)}]" : ""));
        foreach (var (on, by) in required) o.WriteLine($"  {Ids.Short(on)}  {repo.Store.GetChange(on).Summary}  ({by.Author} decided: {by.Reason})  [{Ids.Short(by.Id)}]");
        // Links to other features are kept with the feature: nothing in the change says them.
        foreach (var f in repo.Store.AllFeatures().Where(f => f.Changes.Contains(cid)))
            foreach (var n in f.Needs)
                foreach (var l in n.Links.Where(l => c.Touches.Contains(l.From))) o.WriteLine($"  /{n.On}  {l.ToName}  (used by {l.FromName}; comes along when '/{f.Name}' is released)");
        o.WriteLine("depended on by:");
        foreach (var other in repo.Store.AllChanges().Where(x => x.DependencyIds.Contains(cid)))
            o.WriteLine($"  {Ids.Short(other.Id)}  {other.Summary}  [{other.Origin}]");
        return 0;
    }

    private static int Symbols(Repository repo, string? path, TextWriter o)
    {
        var snap = repo.SnapshotOf(repo.Head);
        foreach (var (file, root) in snap.Files.OrderBy(f => f.Key))
        {
            if (path != null && file != path) continue;
            o.WriteLine($"{file}  [{snap.FileLanguage.GetValueOrDefault(file) ?? "text"}]");
            void Walk(string id, int depth)
            {
                foreach (var c in snap.Children(id))
                {
                    o.WriteLine($"{new string(' ', depth * 2)}{c.Kind} {c.Name}  {Ids.Short(c.Id)}  last edit {Ids.Short(c.LastEditBy ?? c.CreatedBy)}");
                    Walk(c.Id, depth + 1);
                }
            }
            Walk(root, 1);
        }
        return 0;
    }

    private static int Switch(Repository repo, string path, TextWriter o)
    {
        repo.Switch(path);
        o.WriteLine($"Switched to '/{repo.Head}'.");
        return 0;
    }

    private static int Land(Repository repo, string? target, TextWriter o)
    {
        var name = target != null ? repo.ResolveFeaturePath(target) : repo.Head;
        var moved = repo.Land(target);
        var f = repo.Store.GetFeature(name);
        o.WriteLine(moved.Count == 0 ? "Nothing to land." : $"Landed {moved.Count} change(s) from '/{f.Name}' into '/{f.Parent}'.");
        return 0;
    }

    private static int Feature(Repository repo, Args a, TextWriter o)
    {
        switch (a.Positional(1))
        {
            case "switch": return Switch(repo, a.Required(2, "feature"), o);
            case "rename":
            {
                var r = repo.FeatureRename(a.Required(2, "feature"), a.Required(3, "new name"));
                o.WriteLine($"Renamed '/{r.From}' to '/{r.To}'" + (r.Renamed.Count > 1 ? $" ({r.Renamed.Count - 1} sub-feature(s) with it)." : "."));
                foreach (var n in r.Notes) o.WriteLine("  " + n);
                return 0;
            }
            case "delete":
            {
                var r = repo.FeatureDelete(a.Required(2, "feature"), a.Flag("-r") || a.Flag("--recursive"), a.Flag("--force"));
                o.WriteLine($"Deleted {string.Join(", ", r.Deleted.Select(d => "'/" + d + "'"))}.");
                foreach (var n in r.Notes) o.WriteLine("  " + n);
                return 0;
            }
            case "adopt":
            {
                var branch = a.Required(2, "branch");
                var open = repo.Adopt(branch);
                if (open.Count == 0) { o.WriteLine($"'{branch}' is a feature now, and the current one: /{repo.Head}."); return 0; }
                o.WriteLine($"'{branch}' is checked out. It and the first release both changed {string.Join(", ", open.Take(5))}{(open.Count > 5 ? ", ..." : "")}:");
                o.WriteLine("  edit that between the marks, then 'cg record -m <how>'; 'cg discard' takes it back.");
                return 2;
            }
            case "land": return Land(repo, a.Positional(2), o);
            case "new":
            {
                var f = repo.FeatureNew(a.Required(2, "name"), a.Option("--base"));
                o.WriteLine($"Created feature '/{f.Name}' ({repo.BaseLabel(f)}).");
                if (a.Flag("--switch")) { repo.Switch("/" + f.Name); o.WriteLine($"Switched to '/{f.Name}'."); }
                return 0;
            }
            case "list" or null:
                return ListFeatures(repo, a.Positional(2), a.Flag("-r") || a.Flag("--recursive"), a.Flag("--all") || a.Flag("-a"), o);
            case "rebase":
            {
                var name = a.Positional(2) is { } p ? repo.ResolveFeaturePath(p) : repo.Head;
                var onto = a.Option("--onto") ?? throw new CgException("rebase needs --onto <release>");
                repo.Rebase("/" + name, onto);
                o.WriteLine($"'/{name}' now builds on {onto}.");
                return 0;
            }
            case "depend":
            {
                return Needs(repo, repo.FeatureDepend(a.Required(2, "feature"), a.Option("--feature")), o);
            }
            case "needs": return Needs(repo, repo.NeedsOf(a.Positional(2)), o);
            case "export":
            {
                var folder = Path.GetFullPath(a.Required(2, "folder"));
                var r = repo.ExportFeature(folder, a.Option("--feature"));
                o.WriteLine($"{folder} has '/{r.Feature}'{(r.Along.Count > 0 ? " with " + string.Join(", ", r.Along.Select(x => "/" + x.Name)) : "")}: {r.Files} file(s), {r.Written} of them new or changed.");
                if (r.Edits.Count > 0) o.WriteLine($"  with edits that are not recorded yet: {string.Join(", ", r.Edits.Take(5))}{(r.Edits.Count > 5 ? ", ..." : "")}");
                foreach (var p in r.Open) o.WriteLine($"  warning: {p} is there without your unrecorded edits, because another feature changed it as well; record them first");
                foreach (var c in r.Conflicts) o.WriteLine($"  CONFLICT {c.Path} {c.Name}: {Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)}");
                foreach (var n in r.Notes) o.WriteLine($"  warning: {n}");
                return r.Conflicts.Count == 0 ? 0 : 2;
            }
            case "check":
            {
                var names = a.Flag("--all") ? null : a.From(2).SelectMany(p => p.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
                if (names is { Count: 1 }) throw new CgException("Name two features or more to check against each other, or none for all of them");
                if (a.Option("--accept") is { } accept) return Decide(repo.AcceptBreak(accept, a.Option("-m", "--message"), a.Option("--author")), o);
                var r = repo.FeatureCheck(names);
                o.WriteLine($"Checked {r.Features.Count} feature(s) together, {r.Files} file(s): {string.Join(", ", r.Features.Select(f => "/" + f))}");
                foreach (var c in r.Conflicts) o.WriteLine($"  CONFLICT {c.Path} {c.Name}: {Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)}");
                foreach (var b in r.Breaks)
                {
                    o.WriteLine($"  breaks: {b}  [{b.Id}]");
                    if (b.Was != null) o.WriteLine($"          {b.Was.Author} accepted this ({b.Was.Reason}), but the code has changed since");
                }
                foreach (var (b, by) in r.Accepted) o.WriteLine($"  accepted: {b}  ({by.Author}: {by.Reason})  [{Ids.Short(by.Id)}]");
                foreach (var s in r.Shared) o.WriteLine($"  both edit: {s.At} ({string.Join(", ", s.Features.Select(f => "/" + f))}), combined without a conflict");
                if (r.Skipped != null) o.WriteLine($"  warning: {r.Skipped}");
                else if (r.Breaks.Count == 0 && r.Conflicts.Count == 0) o.WriteLine("  nothing found that works in one and not in all of them together");
                return r.Conflicts.Count + r.Breaks.Count == 0 ? 0 : 2;
            }
            case "undepend":
            {
                var (on, still) = repo.FeatureUndepend(a.Required(2, "feature"), a.Option("--feature"));
                if (still.Count == 0) { o.WriteLine($"No longer depends on '/{on}'."); return 0; }
                o.WriteLine($"That is no longer declared, but its code still uses '/{on}':");
                foreach (var l in still) o.WriteLine($"  {l.FromName} uses {l.ToName}");
                o.WriteLine($"If that is wrong: cg deps deny {still[0].FromName} {still[0].ToName} -m <reason>");
                return 0;
            }
            case "help" or "-h" or "--help":
                o.Write(Help.For("feature"));
                return 0;
            default: throw Help.Usage("feature", a.Positional(1));
        }
    }

    private static int Needs(Repository repo, FeatureNeeds r, TextWriter o)
    {
        if (r.Needs.Count == 0) o.WriteLine($"'/{r.Feature}' uses nothing that only other features have.");
        else o.WriteLine($"'/{r.Feature}' needs:");
        foreach (var s in r.Needs)
        {
            o.WriteLine($"  /{s.Need.On}{(s.Need.Declared ? "  (declared)" : "")}{(s.Missing ? "  no longer exists" : "")}");
            foreach (var l in s.Need.Links) o.WriteLine($"    {l.FromName} uses {l.ToName}{(l.Basis == LinkBasis.Declared ? "  (declared)" : "")}{(s.Gone.Contains(l) ? $", which '/{s.Need.On}' no longer has" : "")}");
            foreach (var (l, now) in s.Changed.DistinctBy(c => c.Link.To)) o.WriteLine($"    changed since: {l.ToName}  {Ids.Short(now.Id)} \"{now.Intent}\"");
        }
        foreach (var d in r.Doubts) o.WriteLine($"  not certain: {d}");
        if (r.Along.Count > 0) o.WriteLine($"Released with it, if the release does not have them yet: {string.Join(", ", r.Along.Select(a => "/" + a.Name))}");
        if (r.Needs.Any(s => s.Changed.Count > 0)) o.WriteLine($"When /{r.Feature} fits what has changed: cg feature depend /{r.Needs.First(s => s.Changed.Count > 0).Need.On}{(r.Feature == repo.Head ? "" : " --feature /" + r.Feature)}");
        return 0;
    }

    /// <summary>
    /// Lists features like a directory: the listed feature first, then its sub-features
    /// (a trailing '/' marks ones that have their own sub-features).
    /// </summary>
    private static int ListFeatures(Repository repo, string? pathArg, bool recursive, bool all, TextWriter o)
    {
        var path = all ? "" : pathArg != null ? repo.ResolveFeaturePath(pathArg) : repo.Head;
        if (all) recursive = true;
        if (path.Length > 0 && !repo.Store.HasFeature(path)) throw new CgException($"Unknown feature '/{path}'");
        var features = repo.Store.AllFeatures().ToList();
        bool HasChildren(string name) => features.Any(f => f.Parent == name);
        string Mark(Feature f) => f.Name == repo.Head ? "*" : " ";
        string Count(Feature f) => $"{f.Changes.Count} change{(f.Changes.Count == 1 ? "" : "s")}" +
                                   (f.Notices.Any(n => !n.Read) ? $", {f.Notices.Count(n => !n.Read)} notice(s)" : "");

        if (path.Length == 0) o.WriteLine("  /");
        else
        {
            var self = repo.Store.GetFeature(path);
            o.WriteLine($"{Mark(self)} /{self.Name}   ({repo.BaseLabel(self)}, {Count(self)})" +
                        (self.Needs.Count > 0 ? "   depends on " + string.Join(", ", self.Needs.Select(n => "/" + n.On)) : ""));
        }

        var any = false;
        void Walk(string parent, int depth)
        {
            foreach (var child in repo.Children(parent))
            {
                any = true;
                var label = new string(' ', depth * 2) + child.ShortName + (HasChildren(child.Name) ? "/" : "");
                o.WriteLine($"{Mark(child)} {label,-30} {Count(child)}");
                if (recursive) Walk(child.Name, depth + 1);
            }
        }
        Walk(path, 1);
        if (!any) o.WriteLine("    (no sub-features)  'feature list ..' shows siblings, 'feature list /' the top level");
        return 0;
    }

    private static int Pull(Repository repo, Args a, TextWriter o)
    {
        var from = a.Required(1, "source feature");
        var dry = a.Flag("--dry-run");
        // Unrecorded edits are invisible to cg: say so before the user reads the preview.
        var intoName = a.Option("--into") is { } i ? repo.ResolveFeaturePath(i) : repo.Head;
        if (repo.AffectsHead(intoName))
        {
            var dirty = repo.DirtyFiles();
            if (dirty.Count > 0)
            {
                o.WriteLine($"note: unrecorded edits in {string.Join(", ", dirty.Take(5))}{(dirty.Count > 5 ? ", ..." : "")} are not part of '/{repo.Head}' yet,");
                o.WriteLine("      so they are not compared here. Record them first (record -m \"...\"), then pull.");
                if (!dry) throw new CgException("Pull needs a clean working directory: record or discard your edits first.");
            }
        }
        void Say(PullPreview p)
        {
            foreach (var (user, other, by) in p.LeftOut) o.WriteLine($"  left out {Ids.Short(other.Id)}  {other.Summary}: {by.Author} decided that {Repository.Say(by)} ({by.Reason})  [{Ids.Short(by.Id)}]");
            foreach (var (no, needs) in p.Disputed) o.WriteLine($"  note: {no.Author} says that {Repository.Say(no)}, {needs.Author} that it does; it counts until that is settled (cg deps decisions)");
        }
        var p = repo.Pull(from, a.Option("--symbol"), a.Options("--change"), a.Option("--into"), dry);
        if (p.Changes.Count == 0) { o.WriteLine("Nothing to pull: the target already has those changes."); return 0; }
        var adds = p.Changes.Count - p.Linked.Count;
        o.WriteLine($"{(dry ? "Would pull" : "Pulled")} {p.Changes.Count} change(s) from '/{p.From}' into '/{p.Into}'" +
                    (p.Linked.Count > 0 ? $" ({adds} new, {p.Linked.Count} linked to what '/{p.Into}' already has):" : ":"));
        foreach (var c in p.Changes)
        {
            var note = p.Linked.TryGetValue(c.Id, out var to) ? $"   (already there as {to}: linked, adds nothing)"
                : p.Seeds.Contains(c.Id) ? "" : p.Decided.TryGetValue(c.Id, out var by) ? $"   ({by.Author} decided that it is needed: {by.Reason})" : "   (needed by the selection)";
            o.WriteLine($"  {Ids.Short(c.Id)}  {c.Summary}{note}");
        }
        Say(p);
        return 0;
    }

    /// <summary>What was put on top of another release, in a few words.</summary>
    private static string Parts(Release r)
        => string.Join(", ", (r.With ?? []).Concat(r.Features.Where(f => f.Value.Selected).Select(f => (f.Value.Changes != null ? "part of /" : "/") + f.Key + (f.Value.UpTo != null ? "@" + Ids.Short(f.Value.UpTo) : ""))).Concat(r.Features.Where(f => !f.Value.Selected).Select(f => $"({(f.Value.Changes != null ? "part of " : "")}/{f.Key})")));

    /// <summary>All releases, the newest first.</summary>
    private static List<string> ReleaseLines(Repository repo)
    {
        var latest = repo.LatestRelease();
        return repo.Store.AllReleases().Reverse().Select(r => $"{r.Name,-10} {r.Created:yyyy-MM-dd HH:mm}  {r.Commit[..9]}  " + (r.On == null ? "the start, without any feature"
            : $"on {r.On}: {Parts(r)}") + (r.Name == latest ? "  <- latest" : "")).ToList();
    }

    private static int Release(Repository repo, Args a, TextWriter o)
    {
        switch (a.Positional(1))
        {
            case "trial":
            case "create":
            {
                string[] Named(string option) => (a.Option(option) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var (features, changes, with) = (Named("--features"), Named("--changes"), Named("--with"));
                var trial = a.Positional(1) == "trial";
                if (features.Length + changes.Length + with.Length == 0) throw new CgException("Say what goes in: --features /Banner,/Footer, or --changes <recording> for a part of one, or --with <release> for what a hotfix has");
                var on = a.Option("--on") ?? throw new CgException("Say which release to build on: --on <release>\n" + string.Join("\n", ReleaseLines(repo).Select(l => "  " + l)));
                var r = trial ? repo.TrialRelease(features, on, changes, with)
                    : repo.ReleaseCreate(a.Required(2, "name"), features, on, a.Flag("--allow-conflicts"), a.Flag("--latest"), changes, with);
                var rel = r.Release;
                o.WriteLine($"{(trial ? "Trial" : "Release " + rel.Name)}: {rel.On} + {Parts(rel)} -> " +
                            $"{rel.ChangeSet.Count} change(s), {r.Snapshot.Files.Count} file(s)");
                foreach (var w in r.Added)
                {
                    var need = r.Along.FirstOrDefault(x => x.Name == w.Feature);
                    o.WriteLine(w.From != null ? $"  {w.From} adds, of /{w.Feature}:"
                        : need != null ? $"  with /{w.Feature}: needed by {string.Join(", ", need.NeededBy.Select(n => "/" + n))}{(r.Updated.Contains(w.Feature) ? $"; {rel.On} has an older state of it" : "")}" : $"  /{w.Feature} adds{Stops(w.Feature)}:");
                    const int most = 10;
                    if (w.Recordings.Count > most) o.WriteLine($"    ... {w.Recordings.Count - most} earlier one(s)");
                    foreach (var x in w.Recordings.TakeLast(most)) o.WriteLine($"    {Ids.Short(x.Id)}  {x.Time.ToLocalTime():yyyy-MM-dd}  {x.Author}  \"{x.Intent}\"{(x.Needed ? "  (what you chose builds on it)" : "")}");
                }
                foreach (var f in rel.Features.Where(f => f.Value.Selected && r.Added.All(w => w.Feature != f.Key))) o.WriteLine($"  /{f.Key} adds nothing{Stops(f.Key)}: {rel.On} has all of it");
                string Stops(string feature) => r.Pinned.FirstOrDefault(p => p.Feature == feature) is { } p ? $", up to {Ids.Short(p.UpTo)}{(p.Later > 0 ? $" ({p.Later} later recording(s) stay out)" : "")}" : "";
                foreach (var b in r.Behind.Take(10)) o.WriteLine($"  {b}");
                if (r.Behind.Count > 10) o.WriteLine($"  and {r.Behind.Count - 10} more feature(s) have recordings that are not in it");
                // On an older release a feature is often chosen for one of its recordings.
                if (trial && r.Without.Count > 0 && repo.Store.GetRelease(rel.On!).On != null && r.Added.Any(w => w.Recordings.Count > 1 && rel.Features.GetValueOrDefault(w.Feature) is { Selected: true, Changes: null }))
                    o.WriteLine("  only one of these? --changes <id> takes it without the rest of its feature");
                if (r.Without.Count > 0) o.WriteLine($"  without what the latest release has: {string.Join(", ", r.Without)}");
                foreach (var ad in rel.Adaptations) o.WriteLine($"  adapted: {ad}");
                foreach (var c in rel.Conflicts) o.WriteLine($"  CONFLICT {c.Path} {c.Name}: {Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)}");
                if (rel.Conflicts.Count == 0) o.WriteLine("  no conflicts");
                foreach (var w in (r.Marked ?? []).Concat(r.Warnings ?? [])) o.WriteLine($"  warning: {w}");
                if (!trial)
                {
                    var latest = repo.LatestRelease();
                    o.WriteLine($"  commit {rel.Commit[..9]}, tag {rel.Name}" + (latest == rel.Name ? $", branch {Repository.LatestBranch}" : $"; the latest release is still {latest} (--latest would have changed that)") + "; 'cg push --all' shares it");
                }
                return rel.Conflicts.Count == 0 ? 0 : 2;
            }
            case "list" or null:
                foreach (var l in ReleaseLines(repo)) o.WriteLine(l);
                return 0;
            case "show":
            {
                var r = repo.Store.GetRelease(a.Required(2, "name"));
                o.WriteLine($"{r.Name}: {(r.On == null ? "the start" : "on " + r.On)}, commit {r.Commit}{(r.Name == repo.LatestRelease() ? ", the latest" : "")}");
                foreach (var w in r.With ?? []) o.WriteLine($"  what {w} adds");
                foreach (var (f, x) in r.Features) o.WriteLine($"  {(x.Changes != null ? $"{x.Changes.Count} change(s) of " : "")}/{f}{(x.Commit.Length > 0 ? " at " + x.Commit[..9] : "")}{(x.UpTo != null ? $", up to {Ids.Short(x.UpTo)}{(repo.Store.HasFeature(f) && repo.Store.GetFeature(f).Changes.Where(repo.Store.HasChange).Select(repo.Store.GetChange).FirstOrDefault(c => c.Group == x.UpTo) is { } last ? $" \"{last.Intent.Split('\n')[0]}\"" : "")}" : "")}{(x.NeededBy != null ? $": needed by {string.Join(", ", x.NeededBy.Select(n => "/" + n))}" : "")}");
                foreach (var file in repo.Git.FilesOf(r.Commit).Keys) o.WriteLine($"  {file}");
                foreach (var ad in r.Adaptations) o.WriteLine($"  adapted: {ad}");
                return 0;
            }
            case "export":
                repo.Export(a.Required(2, "name"), Path.GetFullPath(a.Required(3, "directory")));
                o.WriteLine("Exported.");
                return 0;
            case "help" or "-h" or "--help":
                o.Write(Help.For("release"));
                return 0;
            default: throw Help.Usage("release", a.Positional(1));
        }
    }

    private static int Op(Repository repo, Args a, TextWriter o)
    {
        switch (a.Positional(1))
        {
            case "log" or null:
                foreach (var op in repo.Store.Operations().Take(50))
                    o.WriteLine($"{Ids.Short(op.Id)}  {op.Time:yyyy-MM-dd HH:mm:ss}  {op.Command,-15} {op.Description}");
                return 0;
            case "undo":
            {
                var op = repo.Undo();
                o.WriteLine($"Undid {Ids.Short(op.Id)} ({op.Command}). 'cg op undo' again reverses this.");
                return 0;
            }
            case "restore":
                repo.OpRestore(a.Required(2, "operation"));
                o.WriteLine("Restored.");
                return 0;
            case "revert":
            {
                var notes = repo.OpRevert(a.Required(2, "operation"));
                o.WriteLine("Reverted; later operations kept.");
                foreach (var n in notes) o.WriteLine("  " + n);
                return 0;
            }
            case "help" or "-h" or "--help":
                o.Write(Help.For("op"));
                return 0;
            default: throw Help.Usage("op", a.Positional(1));
        }
    }

    /// <summary>cg map: who uses what, across every file of the repository (or of a folder without one).</summary>
    private static int Map(Args a, string cwd, TextWriter o)
    {
        if (a.Positional(1) is "help" or "-h" or "--help") { o.Write(Help.For("map")); return 0; }
        GitFiles all;
        VersionControl.Resolve.CodeCache? cache = null;
        VersionControl.Resolve.CodeGraph? graph = null;
        if (a.Option("--folder") is { } folder)
        {
            var dir = Path.GetFullPath(Path.Combine(cwd, folder));
            if (!Directory.Exists(dir)) throw new CgException($"No folder '{folder}'");
            all = Folder.Read(dir);
        }
        else if (GitRepo.Find(cwd) is { WorkDir: not null } git) (all, cache, graph) = (git.FilesOnDisk(out _), Repository.CodeCacheOf(git, LanguageRegistry.Default), Repository.CodeGraphOf(git, LanguageRegistry.Default));
        else all = Folder.Read(cwd);
        var files = a.Flag("--all") ? all : Attributes.With(Attributes.Map, all);
        var left = files.Count == all.Count ? 0 : all.Keys.Count(p => !files.ContainsKey(p) && LanguageRegistry.Default.ForPath(p) != null);
        var without = left == 0 ? "" : $"{left} file(s) left out by .gitattributes (cg map --all takes them in)";

        var clock = System.Diagnostics.Stopwatch.StartNew();
        CodeMap map;
        try { map = graph != null ? graph.Map(a.Flag("--all") ? "map-all" : "map", files, all.IdOf, LanguageRegistry.Default, cache) : CodeMap.Of(files, LanguageRegistry.Default, cache: cache); }
        catch (VersionControl.Syntax.Grammar.EbnfException e) { throw new CgException("grammar error: " + e.Message); }
        clock.Stop();
        var links = map.Links.Where(l => l.Sure || !a.Flag("--sure")).ToList();
        string From(CodeLink l) => l.From.Parent == null ? l.FromFile : (l.From.Parent is { Parent: not null } p && p.Kind != "namespace" ? p.Name + "." : "") + l.From.Name;

        if (a.Option("--json") is { } json)
        {
            var path = Path.GetFullPath(Path.Combine(cwd, json));
            var index = map.Symbols.Select((s, i) => (s, i)).ToDictionary(x => x.s, x => x.i);
            var kept = links.Where(l => index.ContainsKey(l.To)).ToList();
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                symbols = map.Symbols.Select((s, i) => new { id = i, name = s.Label, kind = s.Kind, @namespace = s.Namespace, file = s.File, line = s.Line + 1 }),
                links = kept.Select(l => new { from = new { name = From(l), kind = l.From.Kind, file = l.FromFile, line = l.From.StartLine + 1 }, to = index[l.To], line = l.Line + 1, sure = l.Sure, why = l.Why }),
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            o.WriteLine($"Wrote {map.Symbols.Count} symbol(s) and {kept.Count} link(s) to {path}.");
            return 0;
        }

        if (a.Positional(1) is { } name)
        {
            var found = map.Find(name);
            if (found.Count == 0) throw new CgException($"Nothing called '{name}' in {map.Files.Count(f => f.Language != null)} file(s){(left > 0 ? "; " + without : "")}");
            const int most = 12;
            foreach (var s in found.Take(most))
            {
                o.WriteLine($"{s.Kind} {s.Label}  {s.File}:{s.Line + 1}");
                var uses = map.UsesOf(s).Where(l => l.Sure || !a.Flag("--sure")).ToList();
                if (uses.Count > 0) o.WriteLine("  uses");
                foreach (var l in uses.OrderBy(l => l.FromFile, StringComparer.Ordinal).ThenBy(l => l.Line)) o.WriteLine($"    {l.To.Kind} {l.To.Label}  {l.To.File}:{l.To.Line + 1}{Doubt(l)}");
                var users = links.Where(l => l.To == s).ToList();
                o.WriteLine(users.Count > 0 ? "  used by" : "  used by nothing found here");
                foreach (var l in users.OrderBy(l => l.FromFile, StringComparer.Ordinal).ThenBy(l => l.Line)) o.WriteLine($"    {l.From.Kind} {From(l)}  {l.FromFile}:{l.Line + 1}{Doubt(l)}");
            }
            if (found.Count > most) o.WriteLine($"... and {found.Count - most} more called '{name}'; name the type too, e.g. Order.{name}");
            return 0;
        }

        var code = map.Files.Where(f => f.Language != null).ToList();
        o.WriteLine($"{code.Count} file(s), {code.Sum(f => f.Length)} lines, read in {clock.ElapsedMilliseconds} ms");
        foreach (var g in code.GroupBy(f => f.Language!.Name).OrderByDescending(g => g.Count()))
        {
            var paths = g.Select(f => f.Path).ToHashSet();
            o.WriteLine($"  {g.Key,-12} {g.Count(),5} file(s) {map.Symbols.Count(s => paths.Contains(s.File)),7} symbol(s) {links.Count(l => paths.Contains(l.FromFile)),7} link(s)");
        }
        if (left > 0) o.WriteLine("  " + without);
        if (map.Skipped.Count > 0) o.WriteLine($"  left out: {map.Skipped.Count} file(s) whose grammar has no <?resolve ?> lines");
        var guesses = links.Count(l => !l.Sure);
        o.WriteLine($"{links.Count} link(s): {links.Count - guesses} sure, {guesses} guessed");
        var top = links.GroupBy(l => l.To).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Label, StringComparer.Ordinal).Take(10).ToList();
        if (top.Count > 0) o.WriteLine("Most used:");
        foreach (var g in top) o.WriteLine($"  {g.Count(),5}  {g.Key.Kind} {g.Key.Label}  {g.Key.File}:{g.Key.Line + 1}");
        if (top.Count > 0) o.WriteLine($"cg map {top[0].Key.Label} shows what it uses and what uses it.");
        return 0;

        static string Doubt(CodeLink l) => l.Sure ? "" : $"  (guess: {l.Why})";
    }

    private sealed class Args(string[] argv)
    {
        /// <summary>
        /// Refuses what the command does not know. An ignored option is a surprise at best; "cg discard Cta.cs" would
        /// throw away every edit, not just those in Cta.cs.
        /// </summary>
        public void Check()
        {
            var words = argv.TakeWhile(x => !x.StartsWith('-')).ToList();
            if (words.Count == 0 || argv.Any(x => x is "-h" or "--help") || words[0] is "help" or "?" || words.Count > 1 && words[1] == "help") return;
            if (Help.Describe(words) is not { } can) return; // an unknown command says so itself
            var plain = 0;
            var spare = "";
            for (var i = 0; i < argv.Length; i++)
            {
                var x = argv[i];
                if (!x.StartsWith('-') || x.Length == 1)
                {
                    if (plain++ == can.Command.Split(' ').Length + can.Arguments) spare = x;
                    continue;
                }
                if (!can.Options.TryGetValue(x, out var value))
                {
                    var near = can.Options.Keys.Select(k => (k, d: Distance(k, x))).Where(c => c.d <= 2 || c.k.StartsWith(x, StringComparison.Ordinal) && x.Length > 3).OrderBy(c => c.d).Select(c => c.k).FirstOrDefault();
                    throw new CgException($"'cg {can.Command}' has no option {x}" + (near != null ? $"; did you mean {near}?"
                        : can.Options.Count > 0 ? $" (it has {string.Join(", ", can.Options.Keys.OrderBy(k => k, StringComparer.Ordinal))})" : "") + $"\nRun 'cg help {words[0]}'.");
                }
                if (!value) continue;
                if (i + 1 >= argv.Length || can.Options.ContainsKey(argv[i + 1])) throw new CgException($"{x} needs a value: {x} <...>. Run 'cg help {words[0]}'.");
                i++;
            }
            if (spare.Length > 0) throw new CgException($"'cg {can.Command}' does not take '{spare}'. Run 'cg help {words[0]}'." + (spare.Contains(' ') ? "" : " (Put text with spaces in quotes.)"));
        }

        private static int Distance(string a, string b)
        {
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (var i = 1; i <= a.Length; i++)
            {
                var corner = row[0];
                row[0] = i;
                for (var j = 1; j <= b.Length; j++) (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
            }
            return row[^1];
        }

        private static readonly HashSet<string> Flags = new()
        {
            "--dry-run", "--with-dependents", "--switch", "--trace", "--tokens", "--time", "--ack", "--allow-conflicts", "--force", "-r", "--recursive", "-a", "--all", "--sure", "--no-take", "--repair", "--share", "--missing",
        };

        private List<string> PositionalList()
        {
            var list = new List<string>();
            for (var i = 0; i < argv.Length; i++)
            {
                if (argv[i].StartsWith('-') && argv[i].Length > 1)
                {
                    if (!Flags.Contains(argv[i])) i++;
                    continue;
                }
                list.Add(argv[i]);
            }
            return list;
        }

        public string? Positional(int i) => PositionalList().ElementAtOrDefault(i);
        public IEnumerable<string> From(int i) => PositionalList().Skip(i);

        public string Required(int i, string what) => Positional(i) ?? throw new CgException($"Missing {what}");

        public string? Option(params string[] names)
        {
            for (var i = 0; i < argv.Length - 1; i++)
                if (names.Contains(argv[i])) return argv[i + 1];
            return null;
        }

        public List<string> Options(string name)
        {
            var list = new List<string>();
            for (var i = 0; i < argv.Length - 1; i++)
                if (argv[i] == name) list.Add(argv[i + 1]);
            return list;
        }

        public bool Flag(string name) => argv.Contains(name);
    }
}
