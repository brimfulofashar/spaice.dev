using ChangeGraph.Engine;
using ChangeGraph.Model;
using ChangeGraph.Storage;
using ChangeGraph.Syntax;

namespace ChangeGraph.Cli;

public static class Program
{

    public static int Main(string[] args)
    {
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
            if (RepoStore.Find(Directory.GetCurrentDirectory()) != null)
            {
                var repo = Repository.Open(Directory.GetCurrentDirectory());
                feature = repo.Head;
                notices = repo.Store.GetFeature(feature).Notices.Count(n => !n.Read);
                if (Environment.GetEnvironmentVariable("CG_PROMPT_FAST") != "1")
                    dirty = repo.DirtyFiles().Count > 0;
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
        switch (cmd)
        {
            case null or "help" or "-h" or "--help" or "?":
                o.Write(a.Positional(1) is { } topic ? Help.For(topic) : Help.All());
                return 0;
            case "remote" when a.Positional(1) == "clone":
            {
                // Outside a repository: it makes one.
                var url = a.Required(2, "url");
                var dir = a.Positional(3) ?? Path.GetFileNameWithoutExtension(url.TrimEnd('/', '\\'));
                var target = Path.GetFullPath(Path.Combine(cwd, dir));
                var repo = Repository.Clone(url, target, a.Option("--name") ?? "origin");
                var f = repo.Store.AllFeatures().Count();
                var rels = repo.Store.AllReleases().Count();
                o.WriteLine($"Cloned into {target}: {f} feature(s), {rels} release(s); current feature: /{repo.Head}");
                return 0;
            }
            case "init":
            {
                var repo = Repository.Init(cwd);
                var r0 = repo.Store.GetRelease("r0");
                o.WriteLine($"Initialised .cg with {r0.ChangeSet.Count} change(s) in release r0; current feature: main");
                return 0;
            }
            case "outline":
            {
                // Works outside a repository: shows how a file splits into units (for writing specs).
                var path = a.Required(1, "file");
                var lang = LanguageRegistry.Default.ForPath(path);
                try { if (lang is { HasGrammar: true }) _ = lang.Grammar; }
                catch (ChangeGraph.Syntax.Grammar.EbnfException e) { throw new CgException("grammar error: " + e.Message); }
                if (a.Flag("--tokens") && lang is { HasGrammar: true })
                {
                    foreach (var line in ChangeGraph.Syntax.Grammar.GrammarOutline.DescribeTokens(File.ReadAllText(path), lang.Grammar))
                        o.WriteLine(line);
                    return 0;
                }
                if (a.Flag("--trace"))
                {
                    ChangeGraph.Syntax.Grammar.GrammarOutline.Trace = line => o.WriteLine("  | " + line);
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
                ChangeGraph.Syntax.Grammar.GrammarOutline.Trace = null;
                Walk(parsed.Root, 1);
                if (a.Flag("--time")) o.WriteLine($"  ({parsed.Lines.Count} lines in {sw.Elapsed.TotalMilliseconds:F1} ms; grammar loaded in {load.Elapsed.TotalMilliseconds:F1} ms)");
                return 0;
            }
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

        var repoAt = Repository.Open(cwd);
        switch (cmd)
        {
            case "status": return Status(repoAt, o);
            case "record":
            {
                var msg = a.Option("-m", "--message") ?? throw new CgException("record needs -m <intent>");
                var r = repoAt.Record(msg, a.Option("--author"));
                if (r.Changes.Count == 0) { o.WriteLine("Nothing to record."); return 0; }
                o.WriteLine($"Recorded {r.Changes.Count} change(s) in group {Ids.Short(r.Changes[0].Group)} on '{repoAt.Head}':");
                foreach (var c in r.Changes) o.WriteLine($"  {Ids.Short(c.Id)}  {c.Summary}{DepNote(c)}");
                foreach (var n in r.Notified) o.WriteLine($"  notified {n}");
                foreach (var d in r.Drift) o.WriteLine($"  warning: snapshot differs from disk for {d}");
                return 0;
            }
            case "discard":
                repoAt.Discard();
                o.WriteLine($"Working directory reset to '{repoAt.Head}'.");
                return 0;
            case "log":
            {
                var name = a.Option("--feature") is { } fl ? repoAt.ResolveFeaturePath(fl) : repoAt.Head;
                return Log(repoAt, name, o);
            }
            case "show": return Show(repoAt, a.Required(1, "change"), o);
            case "deps": return Deps(repoAt, a.Required(1, "change"), o);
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
            case "remote": return Remote(repoAt, a, o);
            case "op": return Op(repoAt, a, o);
            default:
                throw new CgException($"Unknown command '{cmd}'. Run 'cg help'.");
        }
    }

    private static string DepNote(Change c)
        => c.Deps.Count == 0 ? "" : "   <- " + string.Join(", ", c.Deps.Select(d => $"{Ids.Short(d.On)} ({d.Reason})"));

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
        if (s.UnreadNotices > 0) o.WriteLine($"{s.UnreadNotices} unread notice(s): cg notices");
        return 0;
    }

    private static int Log(Repository repo, string feature, TextWriter o)
    {
        var f = repo.Store.GetFeature(feature);
        var status = repo.Store.GetStatus();
        o.WriteLine($"Feature '{f.Name}' ({repo.BaseLabel(f)}): {f.Changes.Count} change(s) of its own");
        foreach (var group in f.Changes.Select(repo.Store.GetChange).GroupBy(c => c.Group))
        {
            var first = group.First();
            o.WriteLine($"* {Ids.Short(first.Group)}  {first.Time:yyyy-MM-dd HH:mm}  {first.Author}  \"{first.Intent}\"" +
                        (first.Origin != f.Name ? $"  [from {first.Origin}]" : ""));
            foreach (var c in group)
            {
                var st = status.Changes.GetValueOrDefault(c.Id);
                var flag = st == null ? "" : st.State switch
                {
                    ChangeState.Revoked => $"  REVOKED: {st.Reason}",
                    ChangeState.Superseded => $"  superseded by {Ids.Short(st.SupersededBy ?? "")}",
                    _ => st.Owner != null ? $"  owner: {st.Owner}" : "",
                };
                o.WriteLine($"    {Ids.Short(c.Id)}  {c.Summary}{flag}");
            }
        }
        foreach (var p in f.Pulls)
            o.WriteLine($"  pulled {p.Changes.Count} change(s) from '{p.From}'" + (p.Symbol != null ? $" for '{p.Symbol}'" : ""));
        return 0;
    }

    private static int Show(Repository repo, string id, TextWriter o)
    {
        foreach (var cid in repo.Store.ResolveChanges(id))
        {
            var c = repo.Store.GetChange(cid);
            o.WriteLine($"change {c.Id}  group {c.Group}  origin {c.Origin}");
            o.WriteLine($"  {c.Time:u}  {c.Author}");
            o.WriteLine($"  intent:  {c.Intent}");
            o.WriteLine($"  summary: {c.Summary}");
            foreach (var op in c.Ops)
                o.WriteLine($"  op {op.Kind}{(op.Placement ? " (placement)" : "")} unit {Ids.Short(op.Unit)} {op.Name ?? op.Path}".TrimEnd());
            foreach (var d in c.Deps) o.WriteLine($"  needs {Ids.Short(d.On)}  {d.Reason}");
            if (c.References.Count > 0) o.WriteLine($"  uses: {string.Join(", ", c.References)}");
            if (c.Resolves != null) o.WriteLine($"  resolves conflict {string.Join(" vs ", c.Resolves.Select(Ids.Short))}");
        }
        return 0;
    }

    private static int Deps(Repository repo, string id, TextWriter o)
    {
        var cid = repo.Store.ResolveChanges(id).Single();
        var c = repo.Store.GetChange(cid);
        o.WriteLine($"{Ids.Short(cid)} {c.Summary}");
        o.WriteLine("depends on:");
        foreach (var d in c.Deps) o.WriteLine($"  {Ids.Short(d.On)}  {repo.Store.GetChange(d.On).Summary}  ({d.Reason})");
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
            case "publish":
            {
                // An --own branch isn't remembered: cg remote push re-publishes remembered branches with everything.
                var own = a.Flag("--own");
                var r = repo.FeaturePublish(a.Positional(2) ?? "/" + repo.Head, a.Option("--remote"), a.Flag("--allow-conflicts"), remember: !own,
                    branchName: a.Option("--branch"), ownWork: own);
                foreach (var line in r.Lines) o.WriteLine(line);
                return 0;
            }
            case "help" or "-h" or "--help":
                o.Write(Help.For("feature"));
                return 0;
            default: throw Help.Usage("feature", a.Positional(1));
        }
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
            o.WriteLine($"{Mark(self)} /{self.Name}   ({repo.BaseLabel(self)}, {Count(self)})");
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
        var p = repo.Pull(from, a.Option("--symbol"), a.Options("--change"), a.Option("--into"), dry);
        if (p.Changes.Count == 0) { o.WriteLine("Nothing to pull: the target already has those changes."); return 0; }
        var adds = p.Changes.Count - p.Linked.Count;
        o.WriteLine($"{(dry ? "Would pull" : "Pulled")} {p.Changes.Count} change(s) from '/{p.From}' into '/{p.Into}'" +
                    (p.Linked.Count > 0 ? $" ({adds} new, {p.Linked.Count} linked to what '/{p.Into}' already has):" : ":"));
        foreach (var c in p.Changes)
        {
            var note = p.Linked.TryGetValue(c.Id, out var to) ? $"   (already there as {to}: linked, adds nothing)"
                : p.Seeds.Contains(c.Id) ? "" : "   (needed by the selection)";
            o.WriteLine($"  {Ids.Short(c.Id)}  {c.Summary}{note}");
        }
        return 0;
    }

    private static int Release(Repository repo, Args a, TextWriter o)
    {
        switch (a.Positional(1))
        {
            case "trial":
            case "create":
            {
                var features = (a.Option("--features") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var trial = a.Positional(1) == "trial";
                var r = trial ? repo.TrialRelease(features, a.Option("--base"))
                    : repo.ReleaseCreate(a.Required(2, "name"), features, a.Option("--base"), a.Flag("--allow-conflicts"));
                var rel = r.Release;
                o.WriteLine($"{(trial ? "Trial" : "Release " + rel.Name)}: {rel.BaseRelease} + [{string.Join(", ", features)}] -> " +
                            $"{rel.ChangeSet.Count} change(s), snapshot {rel.SnapshotHash[..12]}");
                foreach (var ad in rel.Adaptations) o.WriteLine($"  adapted: {ad}");
                foreach (var c in rel.Conflicts) o.WriteLine($"  CONFLICT {c.Path} {c.Name}: {Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)}");
                if (rel.Conflicts.Count == 0) o.WriteLine("  no conflicts");
                if (!trial && a.Flag("--publish"))
                {
                    var p = repo.ReleasePublish(rel.Name, a.Option("--remote"), a.Option("--branch") ?? "main", a.Flag("--force"));
                    foreach (var line in p.Lines) o.WriteLine(line);
                }
                return rel.Conflicts.Count == 0 ? 0 : 2;
            }
            case "list" or null:
                foreach (var r in repo.Store.AllReleases())
                    o.WriteLine($"{r.Name,-10} {r.Created:yyyy-MM-dd HH:mm}  base {r.BaseRelease ?? "-",-6}  {r.ChangeSet.Count,5} change(s)  " +
                                $"{r.SnapshotHash[..12]}  [{string.Join(", ", r.Features.Keys)}]");
                return 0;
            case "show":
            {
                var r = repo.Store.GetRelease(a.Required(2, "name"));
                o.WriteLine($"{r.Name}: base {r.BaseRelease}, snapshot {r.SnapshotHash}");
                foreach (var (f, ids) in r.Features) o.WriteLine($"  feature {f}: {ids.Count} change(s)");
                foreach (var file in r.Files.Keys.OrderBy(k => k)) o.WriteLine($"  {file}");
                foreach (var ad in r.Adaptations) o.WriteLine($"  adapted: {ad}");
                return 0;
            }
            case "export":
                repo.Export(a.Required(2, "name"), Path.GetFullPath(a.Required(3, "directory")));
                o.WriteLine("Exported.");
                return 0;
            case "publish":
            {
                var r = repo.ReleasePublish(a.Required(2, "name"), a.Option("--remote"), a.Option("--branch") ?? "main", a.Flag("--force"));
                foreach (var line in r.Lines) o.WriteLine(line);
                return 0;
            }
            case "help" or "-h" or "--help":
                o.Write(Help.For("release"));
                return 0;
            default: throw Help.Usage("release", a.Positional(1));
        }
    }

    private static int Remote(Repository repo, Args a, TextWriter o)
    {
        switch (a.Positional(1))
        {
            case "add":
            {
                var r = repo.RemoteAdd(a.Required(2, "name"), a.Required(3, "url"));
                o.WriteLine($"Added remote '{r.Name}' ({r.Url}). 'cg remote push' shares this repository; teammates then run 'cg remote clone {r.Url}'.");
                return 0;
            }
            case "fetch":
            case "push":
            {
                var fetch = a.Positional(1) == "fetch";
                var r = fetch ? repo.Fetch(a.Positional(2)) : repo.Push(a.Positional(2));
                foreach (var line in r.Lines) o.WriteLine(line);
                if (fetch && r.Changed)
                {
                    var s = repo.Status();
                    foreach (var c in s.Conflicts) o.WriteLine($"Conflict in {c.Path} {c.Name}: {Ids.Short(c.ChangeA)} vs {Ids.Short(c.ChangeB)} (edit and record to resolve)");
                }
                return 0;
            }
            case "import":
            {
                var into = a.Option("--into") ?? throw new CgException("remote import needs --into <feature>");
                var r = repo.Import(a.Required(2, "git branch, tag or commit"), into, a.Option("--remote"));
                foreach (var line in r.Lines) o.WriteLine(line);
                if (r.Changes.Count > 0) o.WriteLine($"Imported {r.Changes.Count} change(s) into '/{r.Feature}'.");
                return 0;
            }
            case "list" or null:
                foreach (var r in repo.Remotes())
                    o.WriteLine($"{r.Name,-10} {r.Url}   last synced {(r.Synced != null ? r.Synced[..9] : "never")}" +
                                (r.Published.Count > 0 ? $"   publishes {string.Join(", ", r.Published.Select(f => Repository.BranchFor(r, f)))}" : ""));
                return 0;
            case "remove":
                repo.RemoteRemove(a.Required(2, "name"));
                o.WriteLine("Removed.");
                return 0;
            case "help" or "-h" or "--help":
                o.Write(Help.For("remote"));
                return 0;
            default: throw Help.Usage("remote", a.Positional(1));
        }
    }

    private static int Op(Repository repo, Args a, TextWriter o)
    {
        switch (a.Positional(1))
        {
            case "log" or null:
                if (a.Flag("--team") || a.Option("--user") != null)
                {
                    // --team: only what changed features, releases or status; --user alone: everything that person did.
                    var user = a.Option("--user");
                    var ops = repo.EveryOperation()
                        .Where(x => user == null || string.Equals(x.Author, user, StringComparison.OrdinalIgnoreCase))
                        .Where(x => !a.Flag("--team") || Repository.ToShared(x) != null).ToList();
                    if (ops.Count == 0) o.WriteLine(user == null ? "No shared operations yet." : $"No operations by {user}.");
                    var width = Math.Max(8, ops.Select(x => (x.Author ?? "").Length).DefaultIfEmpty(0).Max());
                    foreach (var op in ops.Take(a.Flag("--all") ? int.MaxValue : 50))
                        o.WriteLine($"{Ids.Short(op.Id)}  {op.Time:yyyy-MM-dd HH:mm:ss}  {(op.Author ?? "").PadRight(width)}  {op.Command,-15} {op.Description}");
                    return 0;
                }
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

    private sealed class Args(string[] argv)
    {
        private static readonly HashSet<string> Flags = new()
        {
            "--dry-run", "--with-dependents", "--switch", "--trace", "--tokens", "--time", "--ack", "--allow-conflicts", "--force", "--publish", "--team", "-r", "--recursive", "-a", "--all",
        };

        private List<string> PositionalList()
        {
            var list = new List<string>();
            for (var i = 0; i < argv.Length; i++)
            {
                if (argv[i].StartsWith('-'))
                {
                    if (!Flags.Contains(argv[i])) i++;
                    continue;
                }
                list.Add(argv[i]);
            }
            return list;
        }

        public string? Positional(int i) => PositionalList().ElementAtOrDefault(i);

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
