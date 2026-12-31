using System.Diagnostics;
using System.Text;

namespace ChangeGraph.Tests;

/// <summary>
/// Two people work through one repository elsewhere, with the real cg on this computer:
/// dotnet run --project tests/ChangeGraph.Tests -- end-to-end https://github.com/you/an-empty-repository.git
/// </summary>
internal sealed class EndToEnd
{
    private readonly string _cg, _dir, _address;
    private readonly StringBuilder _report = new();
    private readonly string _withoutGit;
    private int _passed, _failed;

    private EndToEnd(string cg, string dir, string address)
    {
        (_cg, _dir, _address) = (cg, dir, address);
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        _withoutGit = string.Join(Path.PathSeparator, path.Where(p => p.Length > 0 && !new[] { "git", "git.exe", "git.cmd" }.Any(g => File.Exists(Path.Combine(p, g)))));
    }

    public static int Run(string[] args)
    {
        var name = OperatingSystem.IsWindows() ? "cg.exe" : "cg";
        var cg = args.Length > 1 ? Path.GetFullPath(args[1]) : Built(name);
        if (args.Length is 0 or > 2 || cg == null || !File.Exists(cg))
        {
            Console.WriteLine(args.Length is 0 or > 2 ? "Usage: end-to-end <address of an empty repository> [<path of cg>]" : $"{name} is not there: build the solution first, or give its path");
            return 2;
        }
        var dir = Path.Combine(Path.GetTempPath(), "cg-end-to-end-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(dir);
        return new EndToEnd(cg, dir, args[0]).Go();
    }

    /// <summary>The newest cg that was built from this source.</summary>
    private static string? Built(string name)
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at != null; at = at.Parent)
            if (Directory.Exists(Path.Combine(at.FullName, "src", "Tools", "ChangeGraph.Cli", "bin")))
                return Directory.EnumerateFiles(Path.Combine(at.FullName, "src", "Tools", "ChangeGraph.Cli", "bin"), name, SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        return null;
    }

    private int Go()
    {
        Say($"cg:      {_cg}");
        Say($"system:  {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
        Say($"address: {(Uri.TryCreate(_address, UriKind.Absolute, out var u) && u.UserInfo.Length > 0 ? _address.Replace(u.UserInfo + "@", "") : _address)}");
        Say($"folder:  {_dir}");
        Say("git is taken off the path for everything that cg does.\n");
        try { Work(); }
        catch (Stop e) { Say("\nStopped here: " + e.Message); }
        catch (Exception e) { _failed++; Say("\nStopped here: " + e); }
        Say($"\n{_passed} passed, {_failed} failed");
        var file = Path.Combine(_dir, "report.txt");
        File.WriteAllText(file, _report.ToString());
        Console.WriteLine($"The report: {file}");
        return _failed == 0 ? 0 : 1;
    }

    private sealed class Stop(string why) : Exception(why);

    private void Work()
    {
        string ada = Path.Combine(_dir, "ada"), bob = Path.Combine(_dir, "bob");
        const string money = "namespace Shop;\r\n\r\npublic class Money\r\n{\r\n    public decimal Round(decimal x) => x;\r\n\r\n    public decimal Add(decimal a, decimal b) => a + b;\r\n}\r\n";

        Part("Ada starts a project");
        Directory.CreateDirectory(ada);
        Write(ada, "Money.cs", money);
        Write(ada, "Übersicht für alle.txt", "one\ntwo\n");
        Write(ada, "src/deep/Cart.cs", "namespace Shop;\n\npublic class Cart\n{\n    public decimal Total(Money m, decimal a) => m.Round(a);\n}\n");
        Expect("cg init", Cg(ada, "init"), "now release r0");
        Expect("nothing is edited after that", Cg(ada, "status"), "", not: "Money.cs");
        Expect("cg remote add", Cg(ada, "remote", "add", "origin", _address), "Added origin");

        Part("The first push (this may ask for your login; at GitHub a token takes the place of the password)");
        var first = Cg(ada, true, "push", "--all");
        if (first.Code != 0) { Expect("cg push --all", first, "new branch"); throw new Stop("nothing can be shared without this. The repository has to be empty: no README, no licence."); }
        Expect("cg push --all", first, "main");
        Expect("the start goes along", first, "r0");
        Expect("and what cg has worked out", first, "Sent along what 1 commit(s) stand for");

        Part("Bob clones it");
        Expect("cg clone", Cg(_dir, true, "clone", _address, "bob"), "current feature: /main");
        Check("he has the same files", Same(ada, bob));
        Expect("nothing is edited in the clone", Cg(bob, "status"), "", not: "Money.cs");

        Part("Both work on one feature");
        Expect("Ada makes a feature", Cg(ada, "feature", "new", "/checkout", "--switch"), "Switched to '/checkout'");
        Write(ada, "Money.cs", money.Replace("=> x;", "=> decimal.Round(x, 2);"));
        Expect("cg record", Cg(ada, "record", "-m", "Round to two decimals", "--author", "Ada"), "Recorded 1 change(s)");
        Expect("cg push", Cg(ada, true, "push"), "new branch");
        Expect("Bob fetches", Cg(bob, true, "fetch"), "checkout");
        Expect("and switches to it", Cg(bob, "feature", "switch", "/checkout"), "checkout");
        Check("he has her change", Read(bob, "Money.cs").Contains("decimal.Round"));
        Write(bob, "src/deep/Tax.cs", "namespace Shop;\n\npublic class Tax\n{\n    public decimal Of(Money m, decimal a) => m.Round(a * 0.05m);\n}\n");
        Expect("Bob records", Cg(bob, "record", "-m", "Add tax", "--author", "Bob"), "Recorded");
        Expect("Bob pushes", Cg(bob, true, "push"), "checkout");
        Write(ada, "src/deep/Cart.cs", Read(ada, "src/deep/Cart.cs").Replace("m.Round(a)", "m.Round(a) + 1"));
        Expect("Ada records at the same time", Cg(ada, "record", "-m", "Charge shipping", "--author", "Ada"), "Recorded 1 change(s)");
        Expect("her push is refused: Bob was faster", Cg(ada, true, "push"), "cg fetch --merge", code: 1);
        Expect("cg fetch --merge", Cg(ada, true, "fetch", "--merge"), "from origin are in it now");
        Check("both are in the folder", File.Exists(Path.Combine(ada, "src/deep/Tax.cs")) && Read(ada, "src/deep/Cart.cs").Contains("+ 1"));
        Expect("now she can push", Cg(ada, true, "push"), "checkout");
        Expect("Bob gets it", Cg(bob, true, "fetch", "--merge"), "from origin are in it now");
        Check("both have the same files", Same(ada, bob));

        Part("Both change the same line");
        Write(ada, "Money.cs", Read(ada, "Money.cs").Replace("=> a + b;", "=> Round(a + b);"));
        Expect("Ada", Cg(ada, "record", "-m", "Round sums", "--author", "Ada"), "Recorded 1 change(s)");
        Expect("Ada pushes", Cg(ada, true, "push"), "checkout");
        Write(bob, "Money.cs", Read(bob, "Money.cs").Replace("=> a + b;", "=> checked(a + b);"));
        Expect("Bob", Cg(bob, "record", "-m", "Check sums", "--author", "Bob"), "Recorded 1 change(s)");
        Expect("the merge says where", Cg(bob, true, "fetch", "--merge"), "Money.cs", code: 2);
        Check("the file has both", Read(bob, "Money.cs") is var both && both.Contains("Round(a + b)") && both.Contains("checked(a + b)") && both.Contains("<<<<<<<"));
        Write(bob, "Money.cs", money.Replace("=> x;", "=> decimal.Round(x, 2);").Replace("=> a + b;", "=> Round(checked(a + b));"));
        Expect("Bob settles it", Cg(bob, "record", "-m", "Round and check sums", "--author", "Bob"), "Recorded");
        Expect("and pushes", Cg(bob, true, "push"), "checkout");
        Expect("Ada gets it", Cg(ada, true, "fetch", "--merge"), "from origin are in it now");
        Check("both have the same files", Same(ada, bob));

        Part("Why is it like this?");
        Expect("cg log --symbol", Cg(ada, "log", "--symbol", "Money.Round"), "Round to two decimals");
        Expect("a method that both changed", Cg(ada, "log", "--symbol", "Money.Add"), "Check sums");
        Expect("from another feature", Cg(ada, "log", "--symbol", "Tax"), "Add tax");

        Part("A release without main");
        Expect("a feature that is not in it", Cg(ada, "feature", "new", "/later", "--switch"), "Switched");
        Write(ada, "Later.cs", "namespace Shop;\n\npublic class Later { }\n");
        Expect("recorded", Cg(ada, "record", "-m", "Not yet", "--author", "Ada"), "Recorded");
        Expect("cg release create", Cg(ada, "release", "create", "v1", "--features", "/checkout"), "Say which release to build on", code: 1);
        Expect("on the one that is named", Cg(ada, "release", "create", "v1", "--on", "r0", "--features", "/checkout"), "branch latest");
        Expect("cg push --all", Cg(ada, true, "push", "--all"), "v1");
        Expect("Bob gets it", Cg(bob, true, "fetch"), "v1");
        Expect("and sees it", Cg(bob, "release", "list"), "v1");
        Expect("the method is in the release now", Cg(bob, "log", "--symbol", "Money.Round"), "[in v1]");
        Expect("cg release export", Cg(bob, "release", "export", "v1", Path.Combine(_dir, "v1")), "");
        Check("the release has the feature and not the other one", File.Exists(Path.Combine(_dir, "v1", "src", "deep", "Tax.cs")) && !File.Exists(Path.Combine(_dir, "v1", "Later.cs")));

        Part("Two features, each in its own branch");
        Expect("Ada starts one on the latest release", Cg(ada, "feature", "new", "/cta", "--switch"), "base v1");
        Write(ada, "Cta.cs", "namespace Shop;\n\npublic class Cta\n{\n    public string Show(string text) => text;\n}\n");
        Expect("recorded", Cg(ada, "record", "-m", "Call to action", "--author", "Ada"), "Recorded");
        Expect("pushed", Cg(ada, true, "push"), "cta");
        Expect("Bob gets it", Cg(bob, true, "fetch"), "cta");
        Expect("and starts another one", Cg(bob, "feature", "new", "/banner", "--switch"), "base v1");
        Write(bob, "Banner.cs", "namespace Shop;\n\npublic class Banner\n{\n    public string Draw() => new Cta().Show(\"buy\");\n}\n");
        Expect("which uses hers", Cg(bob, "record", "-m", "Banner", "--author", "Bob"), "'/cta' comes along when '/banner' is released");
        Check("her code is not in his branch", !File.Exists(Path.Combine(bob, "Cta.cs")));
        Expect("cg feature export", Cg(bob, "feature", "export", Path.Combine(_dir, "build")), "with /cta");
        Check("has both, to build it", File.Exists(Path.Combine(_dir, "build", "Cta.cs")) && File.Exists(Path.Combine(_dir, "build", "Banner.cs")));
        Expect("Bob pushes", Cg(bob, true, "push"), "banner");
        Expect("Ada gets it", Cg(ada, true, "fetch"), "banner");
        Expect("with the link", Cg(ada, "feature", "needs", "/banner"), "Shop.Banner.Draw uses Shop.Cta.Show");
        Expect("she releases his feature", Cg(ada, "release", "create", "v2", "--on", "v1", "--features", "/banner"), "with /cta: needed by /banner");
        Expect("the release has both", Cg(ada, "release", "show", "v2"), "Cta.cs");
        Expect("a fresh one has nothing else", Cg(ada, "release", "create", "fresh", "--on", "r0", "--features", "/banner"), "without what the latest release has: /checkout");
        Expect("then another feature", Cg(ada, "release", "create", "v3", "--on", "v2", "--features", "/later"), "branch latest");
        Expect("Ada goes on in hers", Cg(ada, "feature", "switch", "/cta"), "cta");
        Expect("has a task", Cg(ada, "task", "new", "Spaces in the text", "--link", "SHOP-12"), "recordings of '/cta' are for it");
        Write(ada, "Cta.cs", "namespace Shop;\n\npublic class Cta\n{\n    public string Show(string text) => text;\n    public string HalfDone() => null;\n}\n");
        Expect("which is not ready", Cg(ada, "record", "-m", "Half done", "--author", "Ada"), "Recorded");
        Write(ada, "Cta.cs", "namespace Shop;\n\npublic class Cta\n{\n    public string Show(string text) => text.Trim();\n    public string HalfDone() => null;\n}\n");
        Expect("and fixes a bug", Cg(ada, "record", "-m", "Trim the text", "--about", "Takes the spaces off both ends", "--by", "a-model", "--author", "Ada"), "\"Spaces in the text\"");
        Expect("says what the file is for", Cg(ada, "purpose", "Cta.cs", "-m", "The button that people press"), "noted");
        Write(ada, "../talk.txt", "Why are there spaces?\n");
        Expect("keeps what was said", Cg(ada, "task", "talk", "SHOP-12", "../talk.txt", "--share"), "Kept as");
        Expect("and something for herself", Cg(ada, "task", "talk", "SHOP-12", "../talk.txt", "--name", "mine"), "only on this computer");
        var fix = Cg(ada, "log").Out.Split('\n').FirstOrDefault(l => l.Contains("Trim the text"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "none";
        Expect("the whole feature would bring both", Cg(ada, "release", "trial", "--on", "v2", "--features", "/cta"), "\"Half done\"");
        var ready = Cg(ada, "log").Out.Split('\n').FirstOrDefault(l => l.Contains("Call to action"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "none";
        Expect("his feature with hers up to where it was ready", Cg(ada, "release", "create", "pinned", "--on", "r0", "--features", "/banner,/cta@" + ready), "2 later recording(s) stay out");
        Expect("is made", Cg(ada, "release", "export", "pinned", Path.Combine(_dir, "pinned")), "");
        Check("without the later ones", !Read(Path.Combine(_dir, "pinned"), "Cta.cs").Contains("HalfDone"));
        Expect("a hotfix for v2 with the fix alone", Cg(ada, "release", "create", "v2.1", "--on", "v2", "--changes", fix), "the latest release is still v3");
        Expect("has it", Cg(ada, "release", "export", "v2.1", Path.Combine(_dir, "v2.1")), "");
        Check("and not the rest", Read(Path.Combine(_dir, "v2.1"), "Cta.cs") is var hot && hot.Contains("text.Trim()") && !hot.Contains("HalfDone"));
        Expect("the next one is told of it", Cg(ada, "release", "trial", "--on", "v3", "--features", "/banner"), "--with v2.1 adds it");
        Expect("cg push --all", Cg(ada, true, "push", "--all"), "v2.1");
        Expect("Bob gets all of them", Cg(bob, true, "fetch"), "release v2");
        Expect("and has the same", Cg(bob, "release", "list"), "on v2: part of /cta");
        Expect("the task", Cg(bob, "task", "show", "SHOP-12"), "Takes the spaces off both ends", not: "mine");
        Expect("with its conversation", Cg(bob, "task", "show", "SHOP-12"), "talk.txt");
        Expect("what the file is for", Cg(bob, "feature", "switch", "/cta"), "cta");
        Expect("as Ada said", Cg(bob, "purpose", "Cta.cs"), "The button that people press");
        Expect("back", Cg(bob, "feature", "switch", "/banner"), "banner");
        Expect("also where it stopped", Cg(bob, "release", "show", "pinned"), "up to " + ready);
        Expect("he takes the fix into the next one", Cg(bob, "release", "create", "v4", "--on", "v3", "--with", "v2.1"), "v2.1 adds, of /cta");
        Expect("shares it", Cg(bob, true, "push", "--all"), "v4");
        Expect("Ada gets it", Cg(ada, true, "fetch"), "release v4");
        Expect("as the latest one", Cg(ada, "release", "list"), "on v3: v2.1  <- latest");
        Expect("with the fix", Cg(ada, "release", "export", "v4", Path.Combine(_dir, "v4")), "");
        Check("on all that v3 has", Read(Path.Combine(_dir, "v4"), "Cta.cs").Contains("text.Trim()") && File.Exists(Path.Combine(_dir, "v4", "Later.cs")));

        Part("What no commit says");
        Expect("Ada goes back to the first one", Cg(ada, "feature", "switch", "/checkout"), "checkout");
        var id = Cg(ada, "log", "--symbol", "Tax.Of").Out.Split('\n').Select(l => l.Trim().Split(' ')[0]).FirstOrDefault(w => w.Length > 5 && w[0] == 'c') ?? "none";
        Expect("Ada marks a change as wrong", Cg(ada, "revoke", id, "-m", "the rate has changed"), "Revoked");
        Expect("cg push takes it along", Cg(ada, true, "push"), "");
        Expect("Bob is told", Cg(bob, true, "fetch"), "was revoked: the rate has changed");
        Expect("and nothing else has changed", Cg(bob, "status"), "No unrecorded edits");

        Part("Cleaning up");
        Expect("Ada goes elsewhere", Cg(ada, "feature", "switch", "/main"), "main");
        Expect("cg feature delete", Cg(ada, "feature", "delete", "/later", "--force"), "Deleted");
        Expect("cg push --remove", Cg(ada, true, "push", "--remove", "later"), "removed");
        Expect("cg fetch --prune", Cg(bob, true, "fetch", "--prune"), "removed");
        Expect("Ada: cg verify", Cg(ada, "verify"), "Everything is in order");
        Expect("Bob: cg verify", Cg(bob, "verify"), "Everything is in order");

        Part("What git makes of it");
        if (Run("git", _dir, false, false, "--version") is not { Code: 0 }) { Say("  git is not installed: left out"); return; }
        Expect("git finds Ada's repository whole", Run("git", ada, false, false, "fsck", "--strict"), "");
        Expect("and nothing edited", Run("git", ada, false, false, "-c", "core.autocrlf=" + (Run("git", ada, false, false, "config", "core.autocrlf").Out.Trim() is { Length: > 0 } a ? a : "false"), "status", "--porcelain"), "", not: "Money.cs");
        Expect("git clones it", Run("git", _dir, false, true, "clone", "-q", "-b", "checkout", _address, "by-git"), "");
        Check("with the same commit", Run("git", Path.Combine(_dir, "by-git"), false, false, "rev-parse", "HEAD").Out.Trim() is { Length: 40 } tip && tip == Run("git", bob, false, false, "rev-parse", "checkout").Out.Trim());
        Expect("and the release", Run("git", Path.Combine(_dir, "by-git"), false, false, "tag", "-l"), "v1");
        Expect("but not cg's own data", Run("git", Path.Combine(_dir, "by-git"), false, false, "for-each-ref"), "", not: "cg/data");
        // A cg-server has it in another place, and no https of its own.
        if (!_address.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) Expect("which is there all the same", Run("git", _dir, false, true, "ls-remote", _address), "refs/cg/data");
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    private static void Write(string dir, string path, string text)
    {
        var file = Path.Combine(dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private static string Read(string dir, string path) => File.ReadAllText(Path.Combine(dir, path));

    /// <summary>Whether two folders have the same files; how lines end is up to git's settings.</summary>
    private static bool Same(string a, string b)
    {
        static Dictionary<string, string> Of(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).Where(f => !f.StartsWith(".git" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToDictionary(f => f, f => File.ReadAllText(Path.Combine(dir, f)).Replace("\r\n", "\n"));
        var (x, y) = (Of(a), Of(b));
        return x.Count == y.Count && x.All(f => y.TryGetValue(f.Key, out var other) && other == f.Value);
    }

    private (int Code, string Out) Cg(string dir, params string[] args) => Run(_cg, dir, true, false, args);
    private (int Code, string Out) Cg(string dir, bool asks, params string[] args) => Run(_cg, dir, true, asks, args);

    /// <param name="asks">It may have to ask for a login: what it says about that goes to the screen.</param>
    private (int Code, string Out) Run(string program, string dir, bool hideGit, bool asks, params string[] args)
    {
        var start = new ProcessStartInfo(program) { WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = !asks, StandardOutputEncoding = Encoding.UTF8 };
        if (!asks) start.StandardErrorEncoding = Encoding.UTF8;
        foreach (var a in args) start.ArgumentList.Add(a);
        if (hideGit) start.Environment["PATH"] = _withoutGit;
        var clock = Stopwatch.StartNew();
        try
        {
            using var p = Process.Start(start)!;
            var error = asks ? Task.FromResult("") : p.StandardError.ReadToEndAsync();
            var text = p.StandardOutput.ReadToEnd() + error.Result;
            p.WaitForExit();
            _report.AppendLine($"    $ {Path.GetFileNameWithoutExtension(program)} {string.Join(' ', args.Select(a => a.Contains("://", StringComparison.Ordinal) ? "<address>" : a.Contains(' ') ? $"\"{a}\"" : a))}   ({clock.ElapsedMilliseconds} ms, exit {p.ExitCode})");
            foreach (var line in text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0).Take(40)) _report.AppendLine("      " + line);
            return (p.ExitCode, text);
        }
        catch (System.ComponentModel.Win32Exception e) { return (-1, e.Message); }
    }

    private void Say(string line)
    {
        Console.WriteLine(line);
        _report.AppendLine(line);
    }

    private void Part(string name) => Say("\n" + name);

    private void Check(string what, bool ok, string? why = null)
    {
        if (ok) _passed++; else _failed++;
        Say($"  {(ok ? "ok  " : "FAIL")}  {what}");
        if (!ok && why != null) Say("        " + why.Trim().Replace("\n", "\n        "));
    }

    private void Expect(string what, (int Code, string Out) got, string says, string? not = null, int code = 0)
        => Check(what, got.Code == code && got.Out.Contains(says, StringComparison.Ordinal) && (not == null || !got.Out.Contains(not, StringComparison.Ordinal)),
            $"exit {got.Code}" + (got.Code != code ? $" and not {code}" : "") + (says.Length > 0 ? $"; expected '{says}'" : "") + (not != null ? $", and not '{not}'" : "") + $":\n{got.Out}");
}
