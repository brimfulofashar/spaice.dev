using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Resolve;
using VersionControl.Storage;
using VersionControl.Syntax;
using VersionControl.Syntax.Grammar;
using VersionControl.Text;

namespace ChangeGraph.Tests;

/// <summary>Minimal test runner: each public static void method in <see cref="Tests"/> is a test.</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (args is ["end-to-end", .. var rest]) return EndToEnd.Run(rest);
        if (args is ["graph", .. var over]) return GraphCheck.Command(over);
        // "part 2 6" is the second of six parts, for several programs to share the work (see tests/all.cs).
        var (part, parts) = (0, 1);
        if (args is ["part", var which, var most, .. var names] && int.TryParse(which, out part) && int.TryParse(most, out parts)) (part, args) = (part - 1, names);
        // Tests never see the settings that somebody has for git: they could name a helper that knows real logins, or asks for
        // them. CG_TEST_GIT_CONFIG names a file to try other settings with.
        if (Environment.GetEnvironmentVariable("CG_TEST_GIT_CONFIG") is { Length: > 0 } other)
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", other);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
        }
        else
        {
            var settings = Path.Combine(Path.GetTempPath(), "cgtest-" + Environment.ProcessId + ".gitconfig");
            File.WriteAllText(settings, "[user]\n\tname = Test\n\temail = test@example.com\n[init]\n\tdefaultBranch = main\n[core]\n\tautocrlf = false\n");
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", settings);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
            AppDomain.CurrentDomain.ProcessExit += (_, _) => File.Delete(settings);
        }
        var tests = typeof(Tests).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0)
            .Where(m => args.Length == 0 || args.Any(a => m.Name.Contains(a, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(m => m.MetadataToken).Where((_, i) => i % parts == part).ToList();
        var failed = 0;
        foreach (var t in tests)
        {
            try
            {
                t.Invoke(null, null);
                Console.WriteLine($"PASS  {t.Name}");
            }
            catch (System.Reflection.TargetInvocationException e)
            {
                failed++;
                Console.WriteLine($"FAIL  {t.Name}\n      {e.InnerException?.GetType().Name}: {e.InnerException?.Message}");
                if (Environment.GetEnvironmentVariable("CG_TEST_TRACE") == "1") Console.WriteLine(e.InnerException?.StackTrace);
            }
        }
        Console.WriteLine($"\n{tests.Count - failed}/{tests.Count} passed");
        return failed == 0 ? 0 : 1;
    }
}

internal sealed class TempRepo : IDisposable
{
    public string Dir { get; }
    public Repository Repo { get; private set; }

    private TempRepo(string dir, Repository repo)
    {
        Dir = dir;
        Repo = repo;
    }

    /// <summary>ChangeGraph in a folder that is a git repository already.</summary>
    public static TempRepo In(string dir, string? from = null) => new(dir, Repository.Init(dir, from: from));

    /// <summary>Reads what was done with git since.</summary>
    public Repository Again()
    {
        Repo.Store.Close();
        return Repo = Repository.Open(Dir);
    }

    public TempRepo(params (string Path, string Text)[] files)
    {
        Dir = Path.Combine(Path.GetTempPath(), "cgtest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Dir);
        foreach (var (p, t) in files) Write(p, t);
        Repo = Repository.Init(Dir, author: "test");
    }

    public void WriteBytes(string path, byte[] bytes)
    {
        var p = System.IO.Path.Combine(Dir, path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, bytes);
    }

    public void Write(string path, string text)
    {
        var p = System.IO.Path.Combine(Dir, path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    public string Read(string path) => File.ReadAllText(System.IO.Path.Combine(Dir, path));

    public void Edit(string path, string find, string replace)
    {
        var text = Read(path);
        Check.True(text.Contains(find), $"edit target not found in {path}: {find.Trim()}");
        Write(path, text.Replace(find, replace));
    }

    public Repository.RecordResult Record(string intent) => Repo.Record(intent, "test");

    /// <summary>Creates a feature by absolute path ("A", "FeatureA/Sub1") and optionally switches to it.</summary>
    public void Feature(string name, bool switchTo = true)
    {
        Repo.FeatureNew("/" + name);
        if (switchTo) Repo.Switch("/" + name);
    }

    public Change ChangeFor(string feature, string summaryContains)
        => Repo.Store.GetFeature(feature).Changes.Select(Repo.Store.GetChange)
            .Last(c => c.Summary.Contains(summaryContains, StringComparison.Ordinal));

    public void Dispose()
    {
        try
        {
            Repo.Store.Close();
            // git keeps its pack files read-only, which Windows will not delete.
            foreach (var f in Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Dir, true);
        }
        catch { /* best effort */ }
    }
}

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what}: expected <{expected}> but was <{actual}>");
    }

    public static void Contains(string haystack, string needle, string what)
        => True(haystack.Contains(needle, StringComparison.Ordinal), $"{what}: expected to contain '{needle}'\n----\n{haystack}\n----");

    public static void NotContains(string haystack, string needle, string what)
        => True(!haystack.Contains(needle, StringComparison.Ordinal), $"{what}: expected NOT to contain '{needle}'\n----\n{haystack}\n----");

    public static int Count(string haystack, string needle)
    {
        var n = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = haystack.IndexOf(needle, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }

    public static TEx Catch<TEx>(Action action) where TEx : Exception
    {
        try { action(); }
        catch (TEx e) { return e; }
        throw new Exception($"expected {typeof(TEx).Name}");
    }

    public static void Throws<TEx>(Action action, string what) where TEx : Exception
    {
        try { action(); }
        catch (TEx) { return; }
        throw new Exception($"{what}: expected {typeof(TEx).Name}");
    }

    public static void Clean(TempRepo r)
    {
        var dirty = r.Repo.DirtyFiles();
        True(dirty.Count == 0, "working directory should match the snapshot, differs in: " + string.Join(", ", dirty));
    }
}

public static partial class Tests
{
    private const string Invoice = """
        using System;

        namespace Shop
        {
            public class InvoiceService
            {
                private decimal rate = 0.05m;

                /// <summary>Tax for an amount.</summary>
                public decimal Calc(decimal amount)
                {
                    return amount * rate;
                }

                public decimal Total(decimal amount)
                {
                    return amount + Calc(amount);
                }

                public decimal Checkout(decimal amount)
                {
                    return Total(amount);
                }
            }
        }

        """;

    // ---- text layer ---------------------------------------------------------------

    public static void Diff3_merges_independent_edits()
    {
        var b = "a\nb\nc\nd\ne\n";
        var r = Diff.Merge3(b, "A\nb\nc\nd\ne\n", "a\nb\nc\nd\nE\n", "x", "y");
        Check.Equal(false, r.Conflict, "conflict");
        Check.Equal("A\nb\nc\nd\nE\n", r.Text, "merged text");
    }

    public static void Diff3_reports_overlapping_edits()
    {
        var r = Diff.Merge3("a\nb\nc\n", "a\nB1\nc\n", "a\nB2\nc\n", "x", "y");
        Check.Equal(true, r.Conflict, "conflict");
        Check.Contains(r.Text, "<<<<<<< x\nB1\n=======\nB2\n>>>>>>> y\n", "markers");
    }

    public static void Diff3_unions_concurrent_member_insertions()
    {
        var b = "class {\n" + Markers.Line("u1") + "}\n";
        var ours = "class {\n" + Markers.Line("u1") + Markers.Line("u2") + "}\n";
        var theirs = "class {\n" + Markers.Line("u1") + Markers.Line("u3") + "}\n";
        var r = Diff.Merge3(b, ours, theirs, "x", "y");
        Check.Equal(false, r.Conflict, "conflict");
        Check.Equal("class {\n" + Markers.Line("u1") + Markers.Line("u2") + Markers.Line("u3") + "}\n", r.Text, "union");
    }

    // ---- semantic layer -----------------------------------------------------------------

    public static void Extracts_csharp_units_with_doc_comments()
    {
        var f = UnitExtractor.Parse("Invoice.cs", Invoice, LanguageRegistry.Default);
        var units = f.Root.SelfAndDescendants().Skip(1).Select(u => $"{u.Kind} {u.Name}").ToList();
        Check.Equal("namespace Shop|class InvoiceService|field rate|method Calc|method Total|method Checkout",
            string.Join("|", units), "units");
        var calc = f.Root.SelfAndDescendants().First(u => u.Name == "Calc");
        Check.Contains(f.Lines[calc.StartLine], "/// <summary>", "doc comment attached");
    }

    public static void Extracts_python_and_javascript_units()
    {
        var py = UnitExtractor.Parse("m.py", "import os\n\n@cache\ndef load(x):\n    return x\n\nclass Repo:\n    def get(self):\n        return load(1)\n", LanguageRegistry.Default);
        Check.Equal("function load|class Repo|function get",
            string.Join("|", py.Root.SelfAndDescendants().Skip(1).Select(u => $"{u.Kind} {u.Name}")), "python units");
        var load = py.Root.SelfAndDescendants().First(u => u.Name == "load");
        Check.Contains(py.Lines[load.StartLine], "@cache", "decorator kept with function");

        var js = UnitExtractor.Parse("m.js", "export function a() {\n  return 1;\n}\n\nclass B {\n  run() {\n    return a();\n  }\n}\nconst c = () => 2;\n", LanguageRegistry.Default);
        Check.Equal("function a|class B|method run|variable c",
            string.Join("|", js.Root.SelfAndDescendants().Skip(1).Select(u => $"{u.Kind} {u.Name}")), "javascript units");
    }

    public static void Snapshot_round_trips_files_exactly()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice), ("app.py", "def f():\n    return 1\n"), ("x.js", "function g() {}\n"), ("notes.txt", "no newline at end"));
        Check.Clean(r);
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) * 2;");
        r.Edit("app.py", "return 1", "return 2");
        r.Record("tweak");
        Check.Clean(r);
        Check.Equal(0, r.Repo.Status().Pending.Count, "pending after record");
    }

    // ---- the scenarios from the design discussion -----------------------------------------

    public static void Rename_is_replayed_onto_a_concurrent_caller()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Write("Invoice.cs", r.Read("Invoice.cs").Replace("Calc(", "CalculateTax("));
        r.Record("Rename Calc: it now covers VAT");
        r.Feature("B");
        r.Edit("Invoice.cs", "        public decimal Checkout", "        public decimal Discounted(decimal a)\n        {\n            return a + Calc(a);\n        }\n\n        public decimal Checkout");
        r.Record("Add discounted price");

        var rel = r.Repo.ReleaseCreate("r1", new[] { "A", "B" });
        Check.Equal(0, rel.Release.Conflicts.Count, "conflicts");
        var text = rel.Snapshot.Render("Invoice.cs");
        Check.Contains(text, "return a + CalculateTax(a);", "B's call follows the rename");
        Check.NotContains(text, "Calc(", "no stale references");
        Check.True(rel.Release.Adaptations.Any(a => a.Contains("Calc -> CalculateTax")), "adaptation reported");
    }

    public static void Partial_pull_takes_a_symbol_and_only_what_it_needs()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "        private decimal rate = 0.05m;\n",
            "        private decimal rate = 0.05m;\n        private int precision = 2;\n");
        r.Edit("Invoice.cs", "        public decimal Checkout(decimal amount)\n        {\n            return Total(amount);\n        }\n",
            "        public decimal Checkout(decimal amount)\n        {\n            return Total(amount) - 1; // new checkout\n        }\n\n" +
            "        public decimal RoundTax(decimal value)\n        {\n            return Math.Round(value, precision);\n        }\n");
        r.Record("Rounding helper and checkout rewrite");

        r.Feature("B");
        var preview = r.Repo.Pull("A", "RoundTax", null, dryRun: true);
        var summaries = preview.Changes.Select(c => c.Summary).ToList();
        Check.True(summaries.Any(s => s.Contains("add method RoundTax")), "helper selected");
        Check.True(summaries.Any(s => s.Contains("add field precision")), "dependency 'precision' included");
        Check.True(!summaries.Any(s => s.Contains("Checkout")), "checkout rewrite not included: " + string.Join("; ", summaries));

        r.Repo.Pull("A", "RoundTax", null);
        var text = r.Read("Invoice.cs");
        Check.Contains(text, "public decimal RoundTax", "helper present in B");
        Check.Contains(text, "private int precision = 2;", "field present in B");
        Check.NotContains(text, "// new checkout", "checkout untouched in B");
        Check.Clean(r);

        // Same ids on both sides: combining A and B later adds nothing twice.
        var rel = r.Repo.TrialRelease(new[] { "A", "B" });
        Check.Equal(0, rel.Release.Conflicts.Count, "conflicts");
        Check.Equal(1, Check.Count(rel.Snapshot.Render("Invoice.cs"), "public decimal RoundTax"), "RoundTax count");
    }

    public static void Withdraw_in_one_feature_keeps_it_in_another()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "        public decimal Checkout", "        public decimal RoundTax(decimal v)\n        {\n            return Math.Round(v, 2);\n        }\n\n        public decimal Checkout");
        r.Record("Add rounding helper");
        var helper = r.ChangeFor("A", "add method RoundTax");

        r.Feature("B");
        r.Repo.Pull("A", "RoundTax", null);
        r.Repo.Switch("A");
        var res = r.Repo.Withdraw(helper.Id, reason: "A no longer needs it");
        Check.NotContains(r.Read("Invoice.cs"), "RoundTax", "gone from A");
        Check.True(res.StillCarriedBy.Contains("B"), "B still carries it");
        Check.Equal("B", r.Repo.Store.GetStatus().Changes[helper.Id].Owner, "ownership moved to B");

        r.Repo.Switch("B");
        Check.Contains(r.Read("Invoice.cs"), "public decimal RoundTax", "still in B");
        Check.True(r.Repo.Notices().Any(n => n.Kind == "ownership"), "B told it now owns the change");
    }

    public static void Withdraw_refuses_to_strand_dependents()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "        public decimal Checkout", "        public decimal Helper(decimal v)\n        {\n            return v;\n        }\n\n        public decimal Checkout");
        r.Record("helper");
        r.Edit("Invoice.cs", "return Total(amount);", "return Helper(Total(amount));");
        r.Record("use helper");
        var helper = r.ChangeFor("A", "add method Helper");
        Check.Throws<CgException>(() => r.Repo.Withdraw(helper.Id), "withdraw with dependents");
        var res = r.Repo.Withdraw(helper.Id, withDependents: true);
        Check.True(res.Removed.Count >= 2, "dependents withdrawn too");
        Check.NotContains(r.Read("Invoice.cs"), "Helper", "helper and its use gone");
        Check.Clean(r);
    }

    public static void Revoke_and_supersede_notify_holders_without_removing()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "return amount * rate;", "return amount * rate * 2;");
        r.Record("double tax");
        var bad = r.ChangeFor("A", "edit method Calc");
        r.Feature("B");
        r.Repo.Pull("A", null, new[] { bad.Id });

        var rev = r.Repo.Revoke(bad.Id, "doubles tax for negative amounts");
        Check.True(rev.Notified.Contains("B"), "B notified");
        Check.Contains(r.Read("Invoice.cs"), "rate * 2", "B keeps it until it decides");
        Check.True(r.Repo.Notices("B").Any(n => n.Kind == "revoked"), "revoked notice");

        r.Repo.Switch("A");
        r.Edit("Invoice.cs", "return amount * rate * 2;", "return Math.Max(0, amount) * rate * 2;");
        r.Record("fix negatives");
        var fix = r.ChangeFor("A", "edit method Calc");
        var notified = r.Repo.Supersede(bad.Id, fix.Id, "fixed version");
        Check.True(notified.Contains("B"), "B offered the fix");
        Check.True(r.Repo.Notices("B").Any(n => n.Kind == "superseded" && n.Message.Contains("cg pull A --change")), "how to adopt");
    }

    public static void Changed_under_you_notice_reaches_users_of_a_symbol()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("B");
        r.Edit("Invoice.cs", "        public decimal Checkout", "        public decimal Fee(decimal a)\n        {\n            return Calc(a) + 1;\n        }\n\n        public decimal Checkout");
        r.Record("fee uses Calc");
        r.Repo.Switch("main");
        r.Feature("A");
        r.Edit("Invoice.cs", "return amount * rate;", "return amount * rate + 0.01m;");
        var rec = r.Record("change tax rounding");
        Check.True(rec.Notified.Any(n => n.StartsWith("B:")), "B notified: " + string.Join(";", rec.Notified));
        Check.True(r.Repo.Notices("B").Any(n => n.Kind == "changed-under-you" && n.Message.Contains("Calc")), "notice text");
    }

    public static void Concurrent_members_at_the_same_spot_both_land()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "            return Total(amount);\n        }\n", "            return Total(amount);\n        }\n\n        public int One() => 1;\n");
        r.Record("one");
        r.Repo.Switch("main");
        r.Feature("B");
        r.Edit("Invoice.cs", "            return Total(amount);\n        }\n", "            return Total(amount);\n        }\n\n        public int Two() => 2;\n");
        r.Record("two");
        var rel = r.Repo.TrialRelease(new[] { "A", "B" });
        Check.Equal(0, rel.Release.Conflicts.Count, "conflicts");
        var text = rel.Snapshot.Render("Invoice.cs");
        Check.Contains(text, "public int One() => 1;", "A's member");
        Check.Contains(text, "public int Two() => 2;", "B's member");
    }

    public static void Conflict_resolution_is_stored_per_pair_and_reused()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) + 2;");
        r.Record("A checkout");
        r.Repo.Switch("main");
        r.Feature("B");
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) + 3;");
        r.Record("B checkout");

        var trial = r.Repo.TrialRelease(new[] { "A", "B" });
        Check.Equal(1, trial.Release.Conflicts.Count, "conflict detected");
        Check.Throws<CgException>(() => r.Repo.ReleaseCreate("bad", new[] { "A", "B" }), "release refuses conflicts");

        // Resolve once, in an integration feature that holds both sides.
        r.Repo.Switch("main");
        r.Feature("fix");
        r.Repo.Pull("A", "Checkout", null);
        r.Repo.Pull("B", "Checkout", null);
        Check.Contains(r.Read("Invoice.cs"), "<<<<<<<", "conflict shown in working directory");
        Check.Equal(1, r.Repo.Status().Conflicts.Count, "status shows conflict");
        var text = r.Read("Invoice.cs");
        var start = text.IndexOf("<<<<<<<", StringComparison.Ordinal);
        var end = text.IndexOf('\n', text.IndexOf(">>>>>>>", StringComparison.Ordinal)) + 1;
        r.Write("Invoice.cs", text[..start] + "            return Total(amount) + 5;\n" + text[end..]);
        var rec = r.Record("combine A and B checkout");
        Check.True(rec.Changes.Any(c => c.Resolves != null), "resolution recorded");
        Check.Equal(0, r.Repo.Status().Conflicts.Count, "resolved");

        // Any later composition of A and B picks the stored resolution up automatically.
        var rel = r.Repo.ReleaseCreate("r1", new[] { "A", "B" });
        Check.Equal(0, rel.Release.Conflicts.Count, "no conflict in release");
        Check.Contains(rel.Snapshot.Render("Invoice.cs"), "return Total(amount) + 5;", "resolution applied");
    }

    public static void Op_revert_undoes_one_operation_and_keeps_later_work()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice), ("README.md", "readme\n"));
        r.Feature("A");
        r.Edit("Invoice.cs", "        public decimal Checkout", "        public decimal RoundTax(decimal v)\n        {\n            return Math.Round(v, 2);\n        }\n\n        public decimal Checkout");
        r.Record("helper");
        r.Feature("B");
        r.Repo.Pull("A", "RoundTax", null);
        var pullOp = r.Repo.Store.Operations().First(o => o.Command == "pull");
        r.Edit("README.md", "readme\n", "readme\nmore\n");
        r.Record("docs");

        r.Repo.OpRevert(pullOp.Id);
        Check.NotContains(r.Read("Invoice.cs"), "RoundTax", "pulled change gone");
        Check.Contains(r.Read("README.md"), "more", "later record kept");
        Check.Clean(r);
    }

    public static void Op_revert_refuses_when_later_work_depends_on_it()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "        public decimal Checkout", "        public decimal RoundTax(decimal v)\n        {\n            return Math.Round(v, 2);\n        }\n\n        public decimal Checkout");
        r.Record("helper");
        r.Feature("B");
        r.Repo.Pull("A", "RoundTax", null);
        var pullOp = r.Repo.Store.Operations().First(o => o.Command == "pull");
        r.Edit("Invoice.cs", "return Total(amount);", "return RoundTax(Total(amount));");
        r.Record("use helper");
        Check.Throws<CgException>(() => r.Repo.OpRevert(pullOp.Id), "revert would strand a dependent");
    }

    public static void Undo_is_itself_undoable()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) + 1;");
        r.Record("edit");
        r.Repo.Undo();
        Check.Contains(r.Read("Invoice.cs"), "return Total(amount);", "undone");
        r.Repo.Undo();
        Check.Contains(r.Read("Invoice.cs"), "return Total(amount) + 1;", "redo via undo");
    }

    public static void Files_can_be_added_and_removed()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice), ("old.txt", "x\n"));
        r.Feature("A");
        File.Delete(Path.Combine(r.Dir, "old.txt"));
        r.Write("Billing/Rules.cs", "namespace Shop\n{\n    public static class Rules\n    {\n        public static int Max() => 3;\n    }\n}\n");
        var rec = r.Record("rules");
        Check.True(rec.Changes.Any(c => c.Summary.Contains("remove file old.txt")), "removal recorded");
        Check.True(rec.Changes.Any(c => c.Summary.Contains("add method Max")), "new file split into units");
        Check.Clean(r);
        r.Repo.Switch("main");
        Check.True(File.Exists(Path.Combine(r.Dir, "old.txt")), "main still has old.txt");
        Check.True(!File.Exists(Path.Combine(r.Dir, "Billing/Rules.cs")), "main lacks the new file");
    }

    public static void Python_rename_is_replayed_too()
    {
        using var r = new TempRepo(("tax.py", "def calc(x):\n    return x * 2\n\n\ndef total(x):\n    return x + calc(x)\n"));
        r.Feature("A");
        r.Write("tax.py", r.Read("tax.py").Replace("calc(", "calculate_tax("));
        r.Record("rename");
        r.Repo.Switch("main");
        r.Feature("B");
        r.Write("tax.py", r.Read("tax.py") + "\n\ndef discounted(x):\n    return calc(x * 0.9)\n");
        r.Record("discount");
        var rel = r.Repo.TrialRelease(new[] { "A", "B" });
        var text = rel.Snapshot.Render("tax.py");
        Check.Contains(text, "return calculate_tax(x * 0.9)", "python caller follows rename");
        Check.NotContains(text, "calc(", "no stale reference");
    }

    /// <summary>Random member edits must always round-trip: snapshot == working directory after each record.</summary>
    private static int SeedCount => int.TryParse(Environment.GetEnvironmentVariable("CG_SEEDS"), out var n) ? n : 12;

    public static void Random_edits_round_trip()
    {
        for (var seed = 1; seed <= SeedCount; seed++)
        {
            var rng = new Random(seed);
            var methods = Enumerable.Range(0, 5).Select(i => $"M{i}").ToList();
            string Body(string name, int v) => $"        public int {name}(int x)\n        {{\n            return x + {v};\n        }}\n";
            string File(List<string> ms, Dictionary<string, int> values, string header) =>
                $"using System;{header}\n\nnamespace N\n{{\n    public class C\n    {{\n" +
                string.Join("\n", ms.Select(m => Body(m, values[m]))) + "    }\n}\n";
            var vals = methods.ToDictionary(m => m, _ => 0);
            var header = "";
            using var r = new TempRepo(("C.cs", File(methods, vals, header)));
            var next = 5;
            for (var step = 0; step < 8; step++)
            {
                var edits = rng.Next(1, 4);
                for (var e = 0; e < edits; e++)
                {
                    switch (rng.Next(5))
                    {
                        case 0:
                            var n = $"M{next++}";
                            methods.Insert(rng.Next(methods.Count + 1), n);
                            vals[n] = 0;
                            break;
                        case 1 when methods.Count > 1:
                            methods.RemoveAt(rng.Next(methods.Count));
                            break;
                        case 2:
                            var m = methods[rng.Next(methods.Count)];
                            vals[m]++;
                            break;
                        case 3:
                            var i = rng.Next(methods.Count);
                            var renamed = methods[i] + "r";
                            vals[renamed] = vals[methods[i]];
                            methods[i] = renamed;
                            break;
                        default:
                            header = header == "" ? "\nusing System.Linq;" : "";
                            break;
                    }
                }
                var previous = r.Read("C.cs");
                r.Write("C.cs", File(methods, vals, header));
                r.Record($"step {step}");
                var dirty = r.Repo.DirtyFiles();
                if (dirty.Count > 0)
                {
                    var rendered = r.Repo.SnapshotOf(r.Repo.Head).Render("C.cs");
                    var dump = Path.Combine(Path.GetTempPath(), $"cg-drift-{seed}-{step}");
                    System.IO.File.WriteAllText(dump + ".disk", r.Read("C.cs"));
                    System.IO.File.WriteAllText(dump + ".prev", previous);
                    System.IO.File.WriteAllText(dump + ".snap", rendered);
                }
                Check.True(dirty.Count == 0, $"seed {seed} step {step}: snapshot drifted from disk");
            }
        }
    }

    /// <summary>Features that edit disjoint members always compose without conflicts and keep every edit.</summary>
    public static void Random_disjoint_features_compose_cleanly()
    {
        for (var seed = 1; seed <= SeedCount; seed++)
        {
            var rng = new Random(seed * 7919);
            string Body(string name, int v) => $"        public int {name}(int x)\n        {{\n            return x + {v};\n        }}\n";
            string File(List<(string Name, int V)> ms) =>
                "namespace N\n{\n    public class C\n    {\n" + string.Join("\n", ms.Select(m => Body(m.Name, m.V))) + "    }\n}\n";
            var baseMethods = Enumerable.Range(0, 9).Select(i => (Name: $"M{i}", V: 0)).ToList();
            using var r = new TempRepo(("C.cs", File(baseMethods)));
            var finals = new Dictionary<string, List<(string Name, int V)>>();
            var removed = new List<string>();
            for (var f = 0; f < 3; f++)
            {
                var feature = $"F{f}";
                r.Repo.Switch("main");
                r.Feature(feature);
                var ms = baseMethods.ToList();
                bool Mine(string n) => n.StartsWith($"M{f}", StringComparison.Ordinal) || n.StartsWith($"M{f + 3}", StringComparison.Ordinal)
                                       || n.StartsWith($"M{f + 6}", StringComparison.Ordinal) || n.StartsWith($"F{f}", StringComparison.Ordinal);
                for (var step = 0; step < 4; step++)
                {
                    var mine = Enumerable.Range(0, ms.Count).Where(i => Mine(ms[i].Name)).ToList();
                    switch (rng.Next(4))
                    {
                        case 0: // add right after one of my members
                            var at = mine.Count > 0 ? mine[rng.Next(mine.Count)] + 1 : ms.Count;
                            ms.Insert(at, ($"F{f}x{step}", 0));
                            break;
                        case 1 when mine.Count > 1:
                            var i = mine[rng.Next(mine.Count)];
                            ms[i] = (ms[i].Name, ms[i].V + 1);
                            break;
                        case 2 when mine.Count > 1:
                            var j = mine[rng.Next(mine.Count)];
                            ms[j] = (ms[j].Name + "r", ms[j].V + 10);
                            break;
                        case 3 when mine.Count > 2:
                            var k = mine[rng.Next(mine.Count)];
                            removed.Add(ms[k].Name);
                            ms.RemoveAt(k);
                            break;
                        default:
                            var m = mine[rng.Next(mine.Count)];
                            ms[m] = (ms[m].Name, ms[m].V + 1);
                            break;
                    }
                    r.Write("C.cs", File(ms));
                    r.Record($"{feature} step {step}");
                    Check.Clean(r);
                }
                finals[feature] = ms.Where(x => Mine(x.Name)).ToList();
            }

            var rel = r.Repo.TrialRelease(new[] { "F0", "F1", "F2" });
            Check.Equal(0, rel.Release.Conflicts.Count, $"seed {seed}: conflicts");
            var text = rel.Snapshot.Render("C.cs");
            foreach (var (feature, ms) in finals)
            foreach (var m in ms)
                Check.Contains(text, Body(m.Name, m.V), $"seed {seed}: {feature}'s {m.Name}");
            foreach (var gone in removed.Where(g => !finals.Values.Any(ms => ms.Any(m => m.Name == g))))
                Check.NotContains(text, $"public int {gone}(", $"seed {seed}: removed {gone}");
        }
    }

    // ---- nested features --------------------------------------------------------------------

    private const string Helper = "        public decimal Helper(decimal v)\n        {\n            return v;\n        }\n\n        public decimal Checkout";

    public static void Nested_feature_follows_its_parent_live()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("FeatureA");
        r.Edit("Invoice.cs", "return amount * rate;", "return amount * rate * 1.1m;");
        r.Record("A: surcharge");
        r.Feature("FeatureA/Sub1");
        Check.Contains(r.Read("Invoice.cs"), "rate * 1.1m", "sub sees parent's work");
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) + 1;");
        r.Record("sub work");

        r.Repo.Switch("FeatureA");
        Check.NotContains(r.Read("Invoice.cs"), "Total(amount) + 1", "parent does not see sub's work");
        r.Edit("Invoice.cs", "return amount + Calc(amount);", "return amount + Calc(amount) + 0;");
        r.Record("A: later work");

        r.Repo.Switch("FeatureA/Sub1");
        var text = r.Read("Invoice.cs");
        Check.Contains(text, "Calc(amount) + 0", "later parent work flows down without a rebase");
        Check.Contains(text, "Total(amount) + 1", "sub keeps its own work");
        Check.Clean(r);
    }

    public static void Feature_paths_resolve_like_directories()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("FeatureA");
        Check.Equal("FeatureA/Sub1", r.Repo.FeatureNew("Sub1").Name, "bare name = child of the current feature");
        Check.Equal("FeatureA/Sub2", r.Repo.FeatureNew("./Sub2").Name, "./ = child");
        Check.Equal("FeatureA/Sub3", r.Repo.FeatureNew("/FeatureA/Sub3").Name, "absolute path");
        Check.Equal("FeatureB", r.Repo.FeatureNew("/FeatureB").Name, "/ = top level");
        Check.Equal("Sibling", r.Repo.FeatureNew("../Sibling").Name, ".. from a top-level feature = top level");

        r.Repo.Switch("Sub2");
        Check.Equal("FeatureA/Sub2", r.Repo.Head, "switch to a child by bare name");
        r.Repo.Switch("../Sub1");
        Check.Equal("FeatureA/Sub1", r.Repo.Head, "switch to a sibling");
        Check.Equal("FeatureA/Sub1/Deep", r.Repo.FeatureNew("Deep").Name, "three levels");
        r.Repo.Switch("..");
        Check.Equal("FeatureA", r.Repo.Head, "switch .. = parent");
        r.Repo.Switch("FeatureB");
        Check.Equal("FeatureB", r.Repo.Head, "bare name with no such child falls back to top level");
        r.Repo.Switch("main");
        Check.Equal("main", r.Repo.Head, "switch main works from anywhere");

        Check.Throws<CgException>(() => r.Repo.Switch(".."), "the root is not a feature");
        Check.Equal(null, r.Repo.FeatureNew("/fix/login").Parent, "a slash is just part of the name when there is no such feature");
        Check.Throws<CgException>(() => r.Repo.FeatureNew("/fix"), "git cannot have both branches");
        Check.Throws<CgException>(() => r.Repo.FeatureNew("/FeatureA/X", "r0"), "nested features take no --base");
    }

    public static void Listing_shows_only_the_children_of_a_path()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("FeatureA");
        r.Repo.FeatureNew("Sub1");
        r.Repo.FeatureNew("Sub2");
        r.Repo.FeatureNew("Sub1/Deep");
        r.Feature("FeatureB");
        string Names(string path) => string.Join(",", r.Repo.Children(path).Select(f => f.ShortName));
        Check.Equal("FeatureA,FeatureB,main", Names(""), "top level");
        Check.Equal("Sub1,Sub2", Names("FeatureA"), "FeatureA's children only");
        Check.Equal("Deep", Names("FeatureA/Sub1"), "one level down");
        Check.Equal("", Names("FeatureB"), "no children");
    }

    public static void Land_moves_a_sub_features_changes_into_its_parent()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("FeatureA");
        r.Feature("FeatureA/Sub1");
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) + 1;");
        r.Record("sub work");
        var landed = r.Repo.Land("FeatureA/Sub1");
        Check.Equal(1, landed.Count, "changes landed");
        Check.Equal(0, r.Repo.Store.GetFeature("FeatureA/Sub1").Changes.Count, "sub keeps nothing of its own");
        Check.Contains(r.Read("Invoice.cs"), "Total(amount) + 1", "sub still sees it, through the parent");
        r.Repo.Switch("FeatureA");
        Check.Contains(r.Read("Invoice.cs"), "Total(amount) + 1", "parent has it now");
        Check.Clean(r);
    }

    public static void Parent_withdraw_is_adopted_by_a_sub_feature_that_depends_on_it()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("FeatureA");
        r.Edit("Invoice.cs", "        public decimal Checkout", Helper);
        r.Record("helper");
        var helper = r.ChangeFor("FeatureA", "add method Helper");
        r.Feature("FeatureA/Sub1");
        r.Edit("Invoice.cs", "return Total(amount);", "return Helper(Total(amount));");
        r.Record("use helper");

        r.Repo.Switch("FeatureA");
        var res = r.Repo.Withdraw(helper.Id, reason: "A drops the helper");
        Check.NotContains(r.Read("Invoice.cs"), "Helper", "gone from parent");
        Check.True(res.AdoptedBy.Any(a => a.StartsWith("FeatureA/Sub1")), "sub adopted it");
        Check.True(r.Repo.Store.GetFeature("FeatureA/Sub1").Changes.Contains(helper.Id), "now the sub's own change");

        r.Repo.Switch("FeatureA/Sub1");
        Check.Contains(r.Read("Invoice.cs"), "public decimal Helper", "sub still builds");
        Check.True(r.Repo.Notices().Any(n => n.Kind == "adopted"), "sub was told");
        Check.Clean(r);
    }

    public static void Releasing_a_sub_feature_brings_its_parents()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("FeatureA");
        r.Edit("Invoice.cs", "        public decimal Checkout", Helper);
        r.Record("helper");
        r.Feature("FeatureA/Sub1");
        r.Edit("Invoice.cs", "return Total(amount);", "return Helper(Total(amount));");
        r.Record("use helper");
        var rel = r.Repo.ReleaseCreate("r1", new[] { "FeatureA/Sub1" });
        var text = rel.Snapshot.Render("Invoice.cs");
        Check.Contains(text, "public decimal Helper", "parent's change included");
        Check.Contains(text, "return Helper(Total(amount));", "sub's change included");
    }

    // ---- symbols created independently in two features ------------------------------------------

    private const string Hello = """
        using System;

        namespace HelloWorld
        {
            class Program
            {
                static void Main(string[] args)
                {
                    Console.WriteLine("Hello, World!");
                }
            }
        }

        """;

    private const string HelloWithoutMain = """
        using System;

        namespace HelloWorld
        {
            class Program
            {
            }
        }

        """;

    /// <summary>The user's case: Feature1.1 and Feature2 each typed test.cs; Feature2 lacks Main.</summary>
    public static void Pulling_a_method_links_to_parents_the_target_created_itself()
    {
        using var r = new TempRepo(("readme.txt", "x\n"));
        r.Feature("main/Feature1");
        r.Feature("main/Feature1/Feature1.1");
        r.Write("test.cs", Hello);
        r.Record("hello world");
        r.Repo.Switch("/main");
        r.Feature("main/Feature2");
        r.Write("test.cs", HelloWithoutMain);
        r.Record("hello world shell");

        var preview = r.Repo.Pull("../Feature1/Feature1.1", "Main", null, dryRun: true);
        Check.Equal("main/Feature1/Feature1.1", preview.From, "resolved source");
        Check.Equal(4, preview.Changes.Count, "closure");
        Check.Equal(3, preview.Linked.Count, "file, namespace and class are linked, not added");
        var added = preview.Changes.Single(c => !preview.Linked.ContainsKey(c.Id));
        Check.Contains(added.Summary, "add method Main", "only Main is new");

        r.Repo.Pull("../Feature1/Feature1.1", "Main", null);
        var text = r.Read("test.cs");
        Check.Equal(Hello, text, "Feature2 now has exactly the hello-world file");
        Check.Equal(0, r.Repo.Status().Conflicts.Count, "no conflicts");
        Check.Clean(r);

        // Later edits on top of the linked symbols work as usual.
        r.Edit("test.cs", "    {\n        static void Main", "    {\n        const int X = 1;\n\n        static void Main");
        r.Record("add constant");
        Check.Clean(r);
        Check.Equal(1, Check.Count(r.Read("test.cs"), "class Program"), "still one class");
    }

    public static void Releases_link_the_same_file_created_in_two_features()
    {
        using var r = new TempRepo(("readme.txt", "x\n"));
        r.Feature("A");
        r.Write("test.cs", Hello);
        r.Record("A adds hello");
        r.Repo.Switch("/main");
        r.Feature("B");
        r.Write("test.cs", HelloWithoutMain.Replace("    class Program\n    {\n    }\n", "    class Program\n    {\n        static int Two() => 2;\n    }\n"));
        Check.Contains(r.Read("test.cs"), "Two()", "test setup");
        r.Record("B adds Two");
        var rel = r.Repo.TrialRelease(new[] { "A", "B" });
        Check.Equal(0, rel.Release.Conflicts.Count, "conflicts");
        var text = rel.Snapshot.Render("test.cs");
        Check.Equal(1, Check.Count(text, "namespace HelloWorld"), "one namespace");
        Check.Equal(1, Check.Count(text, "class Program"), "one class");
        Check.Contains(text, "static void Main", "A's method");
        Check.Contains(text, "static int Two() => 2;", "B's method");
    }

    public static void Same_named_members_with_different_bodies_stay_separate()
    {
        using var r = new TempRepo(("C.cs", "class C\n{\n    int Keep() => 0;\n}\n"));
        r.Feature("A");
        r.Edit("C.cs", "    int Keep() => 0;\n", "    int Keep() => 0;\n\n    int F(int a) => a;\n");
        r.Record("F(int)");
        r.Repo.Switch("/main");
        r.Feature("B");
        r.Edit("C.cs", "    int Keep() => 0;\n", "    int Keep() => 0;\n\n    int F(string s) => s.Length;\n");
        r.Record("F(string)");
        var rel = r.Repo.TrialRelease(new[] { "A", "B" });
        var text = rel.Snapshot.Render("C.cs");
        Check.Contains(text, "int F(int a) => a;", "overload from A");
        Check.Contains(text, "int F(string s) => s.Length;", "overload from B");
    }

    // ---- language-agnostic outline parser ----------------------------------------------------

    private static string Outline(ParsedFile f)
    {
        var lines = new List<string>();
        void Walk(ParsedUnit u, int depth)
        {
            foreach (var c in u.Children)
            {
                var name = c.Kind is "indexer" or "operator" ? c.Kind : c.Name;
                lines.Add($"{new string(' ', depth * 2)}{c.Kind} {name}  {c.StartLine + 1}-{c.EndLine + 1}");
                Walk(c, depth + 1);
            }
        }
        Walk(f.Root, 0);
        return string.Join("\n", lines);
    }

    private static IEnumerable<string> SampleFiles()
        => Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Samples"))
            .Where(f => !f.EndsWith(".expected", StringComparison.Ordinal))
            .Where(f => Environment.GetEnvironmentVariable("CG_SAMPLE") is not { Length: > 0 } only || f.Contains(only))
            .OrderBy(f => f, StringComparer.Ordinal);

    /// <summary>
    /// Every sample file (one or more per language) must produce exactly its hand-written
    /// expected outline. For C#, Python and JavaScript these were confirmed against tree-sitter.
    /// </summary>
    public static void Outline_parser_matches_expected_outlines()
    {
        var failures = new List<string>();
        var checkedCount = 0;
        foreach (var path in SampleFiles())
        {
            var file = Path.GetFileName(path);
            Check.True(LanguageRegistry.Default.ForPath(file) != null, $"no language for {file}");
            var expected = File.ReadAllText(path + ".expected").Replace("\r", "").TrimEnd('\n');
            var actual = Outline(UnitExtractor.Parse(file, File.ReadAllText(path), LanguageRegistry.Default));
            checkedCount++;
            if (expected != actual) failures.Add($"{file} differs.\n--- expected\n{expected}\n--- actual\n{actual}");
        }
        Check.True(failures.Count == 0, string.Join("\n\n", failures));
        Check.True(checkedCount >= 3, "samples found");
    }

    /// <summary>
    /// For every sample: import it, then delete each top-level unit in turn and record, then restore
    /// the original and record. After every step the snapshot must reproduce the file exactly.
    /// </summary>
    public static void Samples_round_trip_through_recording()
    {
        foreach (var path in SampleFiles())
        {
            var file = Path.GetFileName(path);
            var original = File.ReadAllText(path);
            using var r = new TempRepo((file, original));
            Check.Clean(r);
            var parsed = UnitExtractor.Parse(file, original, LanguageRegistry.Default);
            foreach (var unit in parsed.Root.Children)
            {
                var kept = parsed.Lines.Where((_, i) => i < unit.StartLine || i > unit.EndLine);
                r.Write(file, string.Concat(kept));
                r.Record($"remove {unit.Name}");
                Check.True(r.Repo.DirtyFiles().Count == 0, $"{file}: drift after removing {unit.Kind} {unit.Name}");
                r.Write(file, original);
                r.Record($"restore {unit.Name}");
                Check.True(r.Repo.DirtyFiles().Count == 0, $"{file}: drift after restoring {unit.Kind} {unit.Name}");
            }
        }
    }

    /// <summary>
    /// Opt-in smoke test over real code: set CG_CORPUS to a folder. Every file must parse without
    /// throwing, give well-nested non-overlapping units, and round-trip through remove/restore of
    /// (up to CG_CORPUS_UNITS, default 6) top-level units without drift.
    /// </summary>
    private static string DriftDiff(TempRepo r, string file)
    {
        if (Environment.GetEnvironmentVariable("CG_CORPUS_DIFF") != "1") return "";
        var want = File.ReadAllText(Path.Combine(r.Dir, file)).Split('\n');
        var got = (r.Repo.SnapshotOf(r.Repo.Head).RenderAll().GetValueOrDefault(file) ?? "").Split('\n');
        var i = 0;
        while (i < want.Length && i < got.Length && want[i] == got[i]) i++;
        string Show(string[] a) => string.Join("\n", a.Skip(Math.Max(0, i - 2)).Take(7).Select(l => "      |" + l));
        return $"\n    first difference at line {i + 1}\n    disk:\n{Show(want)}\n    snapshot:\n{Show(got)}";
    }

    /// <summary>Opt-in benchmark: CG_BENCH=folder parses every file there 5 times and reports speed.</summary>
    public static void Outline_benchmark()
    {
        var dir = Environment.GetEnvironmentVariable("CG_BENCH");
        if (string.IsNullOrEmpty(dir)) return;
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => LanguageRegistry.Default.ForPath(f) != null).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => (Path: f, Text: File.ReadAllText(f))).ToList();
        VersionControl.Syntax.Grammar.GrammarOutline.Histogram = new();
        foreach (var f in files) UnitExtractor.Parse(Path.GetFileName(f.Path), f.Text, LanguageRegistry.Default); // warm up
        foreach (var (k, v) in VersionControl.Syntax.Grammar.GrammarOutline.Histogram.OrderByDescending(x => x.Value).Take(12)) Console.WriteLine($"    {k,-30} {v,9:N0}");
        VersionControl.Syntax.Grammar.GrammarOutline.Histogram = null;
        VersionControl.Syntax.Grammar.GrammarOutline.LexTicks = VersionControl.Syntax.Grammar.GrammarOutline.ParseTicks = 0;
        var byLang = new SortedDictionary<string, (long Ticks, int Lines)>();
        for (var round = 0; round < 5; round++)
            foreach (var (path, text) in files)
            {
                var lang = LanguageRegistry.Default.ForPath(path)!.Name;
                var t = System.Diagnostics.Stopwatch.GetTimestamp();
                var parsed = UnitExtractor.Parse(Path.GetFileName(path), text, LanguageRegistry.Default);
                var e = System.Diagnostics.Stopwatch.GetTimestamp() - t;
                var cur = byLang.GetValueOrDefault(lang);
                byLang[lang] = (cur.Ticks + e, cur.Lines + (round == 0 ? parsed.Lines.Count : 0));
            }
        double Ms(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / 5;
        foreach (var (lang, v) in byLang)
            Console.WriteLine($"  {lang,-11} {v.Lines,7} lines {Ms(v.Ticks),8:F1} ms  {v.Lines / Math.Max(0.001, Ms(v.Ticks) / 1000):N0} lines/s");
        var cn = VersionControl.Syntax.Grammar.GrammarOutline.Counters;
        Console.WriteLine($"  calls {cn.Calls / 6:N0} computed {cn.Computed / 6:N0} derive {cn.Derive / 6:N0}; recognize {Ms(cn.RecognizeTicks) * 5 / 6:F1} ms, derive {Ms(cn.DeriveTicks) * 5 / 6:F1} ms");
        Console.WriteLine($"  lexing {Ms(VersionControl.Syntax.Grammar.GrammarOutline.LexTicks):F1} ms, parsing {Ms(VersionControl.Syntax.Grammar.GrammarOutline.ParseTicks):F1} ms (grammar languages only)");
    }

    public static void Corpus_round_trip()
    {
        var dir = Environment.GetEnvironmentVariable("CG_CORPUS");
        if (string.IsNullOrEmpty(dir)) return;
        var maxUnits = int.TryParse(Environment.GetEnvironmentVariable("CG_CORPUS_UNITS"), out var m) ? m : 6;
        var failures = new List<string>();
        var stats = new SortedDictionary<string, (int files, int units, int lines, int covered, long ms)>();
        var incomplete = new SortedDictionary<string, List<string>>();
        foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var file = Path.GetFileName(path);
            var lang = LanguageRegistry.Default.ForPath(file);
            if (lang == null) continue;
            var rel = Path.GetRelativePath(dir, path);
            string original;
            try { original = File.ReadAllText(path); } catch { continue; }
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var parsed = UnitExtractor.Parse(file, original, LanguageRegistry.Default);
                sw.Stop();
                var covered = new bool[parsed.Lines.Count];
                var count = 0;
                void Walk(ParsedUnit u, int lo, int hi)
                {
                    var prevEnd = lo - 1;
                    foreach (var c in u.Children)
                    {
                        count++;
                        if (c.StartLine <= prevEnd || c.EndLine > hi || c.EndLine < c.StartLine || string.IsNullOrWhiteSpace(c.Name))
                            failures.Add($"{rel}: bad unit {c.Kind} '{c.Name}' {c.StartLine + 1}-{c.EndLine + 1}");
                        for (var i = Math.Max(0, c.StartLine); i <= Math.Min(c.EndLine, covered.Length - 1); i++) covered[i] = true;
                        prevEnd = c.EndLine;
                        Walk(c, c.StartLine, c.EndLine);
                    }
                }
                Walk(parsed.Root, 0, parsed.Lines.Count - 1);
                var s = stats.GetValueOrDefault(lang.Name);
                stats[lang.Name] = (s.files + 1, s.units + count, s.lines + parsed.Lines.Count,
                    s.covered + covered.Count(b => b), s.ms + sw.ElapsedMilliseconds);
                if (sw.ElapsedMilliseconds > 2000) failures.Add($"{rel}: slow parse {sw.ElapsedMilliseconds} ms");
                if (parsed.HasSyntaxErrors) (incomplete.TryGetValue(lang.Name, out var inc) ? inc : incomplete[lang.Name] = new()).Add(Path.GetFileName(rel));

                using var r = new TempRepo((file, original));
                if (r.Repo.DirtyFiles().Count != 0) { failures.Add($"{rel}: drift on import"); continue; }
                var top = parsed.Root.Children;
                var picks = top.Count <= maxUnits ? top
                    : Enumerable.Range(0, maxUnits).Select(i => top[i * (top.Count - 1) / (maxUnits - 1)]).Distinct().ToList();
                foreach (var unit in picks)
                {
                    r.Write(file, string.Concat(parsed.Lines.Where((_, i) => i < unit.StartLine || i > unit.EndLine)));
                    r.Record($"remove {unit.Name}");
                    if (r.Repo.DirtyFiles().Count != 0) { failures.Add($"{rel}: drift after removing {unit.Kind} {unit.Name}" + DriftDiff(r, file)); break; }
                    r.Write(file, original);
                    r.Record($"restore {unit.Name}");
                    if (r.Repo.DirtyFiles().Count != 0) { failures.Add($"{rel}: drift after restoring {unit.Kind} {unit.Name}" + DriftDiff(r, file)); break; }
                }
            }
            catch (Exception e) { failures.Add($"{rel}: {e.GetType().Name}: {e.Message}"); }
        }
        foreach (var (lang, s) in stats)
            Console.WriteLine($"  {lang,-11} {s.files,4} files {s.lines,7} lines {s.units,6} units  {100.0 * s.covered / Math.Max(1, s.lines),5:F1}% in units  {s.ms,5} ms"
                + (incomplete.TryGetValue(lang, out var bad) ? $"  {bad.Count} not fully parsed: {string.Join(" ", bad.Take(6))}" : ""));
        Check.True(failures.Count == 0, failures.Count + " problem(s):\n" + string.Join("\n", failures.Take(60)));
    }

    /// <summary>
    /// Doc comments are read as rr's own parser reads them (each case below was run through rr's
    /// generated parser): valid wherever a production may start next, also several in a row, and an
    /// ordinary comment inside parentheses or a production's head; an error where rr lexes a doc
    /// comment but no production follows.
    /// </summary>
    public static void Doc_comments_are_read_as_rr_reads_them()
    {
        var valid = new[]
        {
            "/** a */\n/** b */\nx ::= 'a'\n",
            "<?a?>\n/** after PI */\nx ::= 'a'\n",
            "x ::= 'a' /** for y */\ny ::= 'b'\n",
            "/* plain */\n/** doc */\nx ::= 'a'\n",
            "/** doc */\n/* plain */\nx ::= 'a'\n",
            "/** doc */\n// line\nx ::= 'a'\n",
            "x ::= ( /** in parens */ 'a' )\n",
            "x ::= 'a' /* ws: explicit */ /** d */\ny ::= 'b'\n",
            "x /** between name and ::= */ ::= 'a'\n",
            "x ::= 'a' - /** after minus */ 'b'\n",
            "x ::= 'a' ** /** after ** */ ','\n",
        };
        var invalid = new[]
        {
            "x ::= 'a' /** mid */ 'b'\n",
            "x ::= 'a'\n  | /** alt */ 'b'\n",
            "x ::= 'a'\n/** before tokens */\n<?TOKENS?>\ny ::= 'b'\n",
            "x ::= 'a'\n/** at end */\n",
            "x ::= y\n<?TOKENS?>\ny ::= 'b'\n/** pref */\ny << z\nz ::= 'c'\n",
            "x ::= 'a'\n/** before ENCORE */\n<?ENCORE?>\n",
        };
        foreach (var g in valid)
        {
            try { EbnfGrammar.Parse(g); }
            catch (EbnfException e) { throw new Exception($"rejected, but rr accepts it: {g.Replace("\n", " ")}: {e.Message}"); }
        }
        foreach (var g in invalid)
            Check.Throws<EbnfException>(() => EbnfGrammar.Parse(g), $"accepted, but rr rejects it: {g.Replace("\n", " ")}");

        // Annotations from several doc comments in a row are merged; the nearest one wins.
        var merged = EbnfGrammar.Parse("/** @unit class @name a */\n/** @name b */\nx ::= a b\n<?TOKENS?>\na ::= 'a'\nb ::= 'b'\n");
        var x = merged.Productions.Single(p => p.Name == "x");
        Check.Equal("class", x.Tags["unit"], "unit from the first doc comment");
        Check.Equal("b", x.Tags["name"], "name from the nearest doc comment");
        // '@' inside a word or quotes is not an annotation.
        var plain = EbnfGrammar.Parse("/** user@host and '@interface' */\nx ::= 'a'\n");
        Check.True(plain.Productions[0].Tags.Count == 0, "no annotations in user@host or '@interface'");
        // A doc comment that rr reads as an ordinary comment keeps its annotations out, with a warning.
        var ignored = EbnfGrammar.Parse("x ::= ( /** @unit class */ 'a' )\n");
        Check.True(ignored.Productions[0].Tags.Count == 0 && ignored.Warnings.Count == 1, "annotations in an ordinary comment are ignored with a warning");
    }

    /// <summary>
    /// Every outline grammar must be valid rr notation, so it can be pasted into
    /// https://www.bottlecaps.de/rr/ui. Checked independently of our own EBNF reader: rr's own grammar
    /// of the notation (RrNotation/rr/outline.ebnf) parses each grammar file completely, and finds as
    /// many productions as our reader does.
    /// </summary>
    public static void Grammars_are_valid_rr_notation()
    {
        var rr = LanguageRegistry.Load(Path.Combine(AppContext.BaseDirectory, "RrNotation"));
        var languages = LanguageRegistry.Default.All.Where(l => l.HasGrammar).ToList();
        Check.True(languages.Count >= 19, $"grammars found: {languages.Count}");
        foreach (var lang in languages)
        {
            var parsed = UnitExtractor.Parse(lang.Name + ".ebnf", lang.GrammarText!, rr);
            Check.True(parsed.Language?.Name == "rr", "rr notation grammar loads");
            Check.True(!parsed.HasSyntaxErrors, $"{lang.Name}: outline.ebnf is not valid rr notation");
            var count = parsed.Root.Children.Count(u => u.Kind == "production");
            var expected = lang.Grammar.Source.Productions.Count;
            Check.True(count == expected, $"{lang.Name}: rr finds {count} productions, our reader {expected}");
        }
    }


    /// <summary>A feature path is looked up under the current feature first, then from the top level.</summary>
    public static void Feature_paths_resolve_relative_then_absolute()
    {
        using var r = new TempRepo(("a.cs", "class A {}\n"));
        r.Feature("Feature1", switchTo: false);
        r.Feature("Feature2", switchTo: false);
        r.Feature("Feature2/Feature2.1", switchTo: false);
        r.Feature("Feature1/Feature2", switchTo: false); // a child named like a top-level feature

        r.Repo.Switch("/main");
        r.Repo.Switch("Feature1");
        Check.Equal("Feature1", r.Repo.Head, "from main: a top-level sibling");
        r.Repo.Switch("Feature2/Feature2.1");
        Check.Equal("Feature2/Feature2.1", r.Repo.Head, "from Feature1: a path under another top-level feature");
        r.Repo.Switch("/Feature1");
        r.Repo.Switch("Feature2");
        Check.Equal("Feature1/Feature2", r.Repo.Head, "a child wins over a top-level feature of the same name");
        r.Repo.Switch("..");
        r.Repo.Switch("/Feature2");
        Check.Equal("Feature2", r.Repo.Head, "'/' always means the top level");
        r.Repo.Switch("Feature2.1");
        Check.Equal("Feature2/Feature2.1", r.Repo.Head, "a bare name is a child first");
        var e = Check.Catch<CgException>(() => r.Repo.Switch("Nope/Deeper"));
        Check.Contains(e.Message, "neither '/Feature2/Feature2.1/Nope/Deeper'", "the error names both places it looked");
        Check.Throws<CgException>(() => r.Repo.Switch("../Feature1"), "explicitly relative paths do not fall back");
    }

    // ---- sharing through git ------------------------------------------------------------------

    private const string CalcCs = """
        namespace Demo;

        public class Calc
        {
            public int Add(int a, int b) => a + b;

            public int Sub(int a, int b) => a - b;
        }
        """;

    /// <summary>A folder deleted at the end of a test (git makes some files read-only).</summary>
    internal sealed class TempFolder(string prefix) : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..8]);

        public void Dispose()
        {
            try
            {
                if (!Directory.Exists(Path)) return;
                foreach (var f in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(Path, true);
            }
            catch { /* best effort */ }
        }
    }

    /// <summary>A bare git repository in a temp folder, standing in for GitHub.</summary>
    private static TempFolder BareRemote()
    {
        var dir = new TempFolder("cgremote-");
        Git(null, "init", "--bare", "--quiet", dir.Path);
        return dir;
    }

    private static string Git(string? cwd, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = cwd ?? Path.GetTempPath(),
        };
        foreach (var a in new[] { "-c", "user.name=Plain Git", "-c", "user.email=git@example.com" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new Exception($"git {string.Join(" ", args)}: {error}");
        return output;
    }

    private static readonly bool GitIsThere = Works(() => Git(null, "--version"));
    private static bool Works(Action action) { try { action(); return true; } catch (Exception) { return false; } }

    private static bool NoGit()
    {
        if (GitIsThere) return false;
        Console.WriteLine("      (skipped: git is not installed)");
        return true;
    }

    /// <summary>The check that only looks at features that have to do with each other, compared with one of all against all.</summary>
    private static FeatureCheckReport Checked(Repository repo)
    {
        var quick = repo.FeatureCheck();
        repo.InGroups = false;
        var whole = repo.FeatureCheck();
        repo.InGroups = true;
        Check.Equal(string.Join("\n", whole.Breaks), string.Join("\n", quick.Breaks), "what the quick check finds");
        return quick;
    }

    // ---- git -------------------------------------------------------------------------------------------

    private static string Ids_(Repository repo, string feature) => string.Join(" ", repo.Store.GetFeature(feature).Changes.Order(StringComparer.Ordinal));

    public static void CommitsMadeWithGitAreChanges()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("Calc.cs", CalcCs), ("notes.txt", "one\n"));
        Git(r.Dir, "checkout", "-q", "-b", "fix/add");
        r.Edit("Calc.cs", "a + b;", "checked(a + b);");
        Git(r.Dir, "commit", "-qam", "Checked add\n\nIt could overflow.");
        r.Write("notes.txt", "two\n");
        Git(r.Dir, "commit", "-qam", "Notes");
        var repo = r.Again();
        Check.Equal("fix/add", repo.Head, "the branch that is checked out is the current feature");
        var changes = repo.Store.GetFeature("fix/add").Changes.Select(repo.Store.GetChange).ToList();
        Check.Equal("Checked add: edit method Add | Notes: edit file notes.txt", string.Join(" | ", changes.Select(c => $"{c.Intent}: {c.Summary}")), "each commit's changes, unit by unit");
        Check.Equal("Plain Git", changes[0].Author, "by their author");

        // And the other way round.
        r.Edit("Calc.cs", "a - b;", "checked(a - b);");
        r.Record("Checked sub");
        Check.Equal("", Git(r.Dir, "status", "--porcelain"), "git has nothing left to commit");
        Check.Equal("Checked sub|test", Git(r.Dir, "log", "-1", "--format=%s|%an").Trim(), "a recording is a commit");
        Check.Contains(Git(r.Dir, "show", "HEAD:Calc.cs"), "checked(a - b)", "with the files");

        // Amended, and thrown away.
        r.Edit("Calc.cs", "checked(a - b)", "unchecked(a - b)");
        Git(r.Dir, "commit", "-qa", "--amend", "-m", "Unchecked sub");
        repo = r.Again();
        Check.Equal("Checked add | Notes | Unchecked sub", string.Join(" | ", repo.Store.GetFeature("fix/add").Changes.Select(c => repo.Store.GetChange(c).Intent)), "an amended commit replaces the one it was");
        Git(r.Dir, "reset", "-q", "--hard", "HEAD~2");
        Check.Equal(1, r.Again().Store.GetFeature("fix/add").Changes.Count, "commits that were reset are gone");
        Git(r.Dir, "checkout", "-q", "main");
        Git(r.Dir, "branch", "-qD", "fix/add");
        Check.True(!r.Again().Store.HasFeature("fix/add"), "a deleted branch is a deleted feature");
        Check.Equal("", Git(r.Dir, "fsck", "--strict", "--no-dangling").Trim(), "git finds nothing wrong");
        InOrder(r, "after work with git");
    }

    public static void RewrittenCommitsKeepTheirChanges()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("Calc.cs", CalcCs), ("a.txt", "a\n"));
        Git(r.Dir, "checkout", "-q", "-b", "x");
        r.Edit("Calc.cs", "a + b;", "checked(a + b);");
        Git(r.Dir, "commit", "-qam", "Checked add");
        r.Write("new.cs", TwoUnits(7));
        Git(r.Dir, "add", ".");
        Git(r.Dir, "commit", "-qm", "New file");
        var before = Ids_(r.Again(), "x");
        Git(r.Dir, "checkout", "-q", "main");
        r.Write("a.txt", "b\n");
        Git(r.Dir, "commit", "-qam", "Other work");
        Git(r.Dir, "checkout", "-q", "-b", "picked");
        Git(r.Dir, "cherry-pick", "x~1", "x");
        Git(r.Dir, "checkout", "-q", "x");
        Git(r.Dir, "rebase", "-q", "main");
        var repo = r.Again();
        var other = Ids_(repo, "main");
        Check.Equal(string.Join(" ", (before + " " + other).Split(' ').Order(StringComparer.Ordinal)), Ids_(repo, "x"), "rebased commits are the same changes");
        Check.Equal(Ids_(repo, "x"), Ids_(repo, "picked"), "and so are cherry-picked ones");
        InOrder(r, "after a rebase");
    }

    public static void EveryoneReadsTheSameChanges()
    {
        if (NoGit()) return;
        using var server = BareRemote();
        using var alice = new TempRepo(("Calc.cs", CalcCs), ("b.txt", "b\n"));
        alice.Feature("a");
        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("Checked add");
        alice.Feature("b");
        alice.Write("b.txt", "bb\n");
        alice.Repo.Record("Longer", "test", new[] { "b.txt -> Calc.Add: is about it" });
        alice.Repo.ReleaseCreate("v1", new[] { "/a", "/b" });
        Git(alice.Dir, "remote", "add", "origin", server.Path);
        Git(alice.Dir, "push", "-q", "--all", "origin");
        Git(alice.Dir, "push", "-q", "--tags", "origin");

        using var folder = new TempFolder("cgclone-");
        Git(null, "clone", "-q", "-b", "main", server.Path, folder.Path);
        using var bob = TempRepo.In(folder.Path);
        Check.Equal("a b main", string.Join(" ", bob.Repo.Store.AllFeatures().Select(f => f.Name)), "branches of the other repository are features");
        foreach (var f in new[] { "a", "b" }) Check.Equal(Ids_(alice.Repo, f), Ids_(bob.Repo, f), $"/{f} has the same changes with the same ids");
        Check.True(bob.Repo.Store.GetRelease("r0").ChangeSet.SequenceEqual(alice.Repo.Store.GetRelease("r0").ChangeSet), "from the first on");
        Check.Equal("method Demo.Calc.Add", bob.Repo.Store.GetChange(bob.Repo.Store.GetFeature("b").Changes[0]).Declared![0].Name, "what the author said travels in the commit");
        var (his, hers) = (bob.Repo.Store.GetRelease("v1"), alice.Repo.Store.GetRelease("v1"));
        Check.True(his.ChangeSet.SequenceEqual(hers.ChangeSet) && his.Commit == hers.Commit, "a release is read from its tag");

        // He goes on with her feature.
        bob.Repo.Switch("/a");
        Check.Equal("a", Git(bob.Dir, "branch", "--show-current").Trim(), "it is a branch here now");
        bob.Edit("Calc.cs", "a - b;", "checked(a - b);");
        bob.Record("Checked sub");
        Git(bob.Dir, "push", "-q", "origin", "a");
        Git(alice.Dir, "fetch", "-q", "origin", "a:a");
        Check.Equal(Ids_(bob.Repo, "a"), Ids_(alice.Again(), "a"), "she gets it with git");
        InOrder(alice, "after a fetch");
        InOrder(bob, "in a clone");
    }

    public static void ChangesThatWereMovedStayTheSameForEveryone()
    {
        if (NoGit()) return;
        using var server = BareRemote();
        using var alice = new TempRepo(("Calc.cs", CalcCs), ("b.txt", "b\n"));
        alice.Feature("z/source");
        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("Checked add");
        alice.Edit("Calc.cs", "a - b;", "checked(a - b);");
        alice.Record("Checked sub");
        alice.Feature("a");
        alice.Repo.Pull("/z/source", "Add", null);
        alice.Write("b.txt", "bb\n");
        alice.Record("Longer");
        alice.Repo.Withdraw(alice.ChangeFor("a", "b.txt").Id, reason: "not yet");
        alice.Feature("a/part");
        alice.Write("b.txt", "part\n");
        alice.Record("Part");
        alice.Repo.Switch("/a");
        alice.Edit("Calc.cs", "namespace Demo;", "namespace Demo; // all of it");
        alice.Record("Remark");
        Git(alice.Dir, "push", "-q", "--all", server.Path);
        Git(alice.Dir, "push", "-q", "--tags", server.Path);
        using var folder = new TempFolder("cgclone-");
        Git(null, "clone", "-q", "-b", "a", server.Path, folder.Path);
        using var bob = TempRepo.In(folder.Path);
        foreach (var f in new[] { "z/source", "a", "a/part" }) Check.Equal(Ids_(alice.Repo, f), Ids_(bob.Repo, f), $"/{f} has the same changes with the same ids");
        InOrder(bob, "in a clone of it");

        // Both have the parent and the sub-feature, and both let the sub-feature follow: with the same commit.
        bob.Repo.Switch("/a/part");
        bob.Repo.Switch("/a");
        alice.Edit("Calc.cs", "// all of it", "// some of it");
        alice.Record("Another remark");
        Git(bob.Dir, "pull", "-q", alice.Dir, "a");
        bob.Again();
        Check.Equal(Git(alice.Dir, "rev-parse", "a+part"), Git(bob.Dir, "rev-parse", "a+part"), "following gives everyone the same commit");
    }

    public static void ARepositoryThatIsPushedToMakesReleases()
    {
        if (NoGit()) return;
        using var server = BareRemote();
        using var work = new TempFolder("cgplain-");
        Git(null, "clone", "-q", server.Path, work.Path);
        Git(work.Path, "checkout", "-q", "-B", "main");
        void Push(string branch, string from, params (string Path, string Text)[] files)
        {
            Git(work.Path, "checkout", "-q", "-B", branch, from);
            foreach (var (p, t) in files) File.WriteAllText(Path.Combine(work.Path, p), t);
            Git(work.Path, "add", ".");
            Git(work.Path, "commit", "-qm", "Work on " + branch);
            Git(work.Path, "push", "-q", "origin", branch);
        }
        File.WriteAllText(Path.Combine(work.Path, "Calc.cs"), CalcCs);
        Git(work.Path, "add", ".");
        Git(work.Path, "commit", "-qm", "Start");
        Git(work.Path, "push", "-q", "origin", "main");
        Repository.Init(server.Path).Store.Close();
        Push("a", "main", ("Calc.cs", CalcCs.Replace("a + b;", "checked(a + b);")));
        Push("a+part", "a", ("part.txt", "part\n"));
        Push("a", "a", ("a.txt", "a\n"));
        Push("b", "main", ("Calc.cs", CalcCs.Replace("a - b;", "checked(a - b);")));

        var repo = Repository.Open(server.Path);
        Check.Equal("a a/part b main", string.Join(" ", repo.Store.AllFeatures().Select(f => f.Name)), "what was pushed are features");
        Check.Equal(Git(work.Path, "rev-parse", "a+part"), Git(server.Path, "rev-parse", "a+part"), "nobody's branch is moved");
        Check.Equal(0, repo.FeatureCheck().Conflicts.Count, "they fit together");
        repo.ReleaseCreate("v1", new[] { "/a/part", "/b" });
        repo.Store.Close();
        Git(work.Path, "fetch", "-q", "--tags");
        var calc = Git(work.Path, "show", "v1:Calc.cs");
        Check.True(calc.Contains("checked(a + b)") && calc.Contains("checked(a - b)"), "a release has both");
        Check.Equal("Calc.cs a.txt part.txt", Git(work.Path, "ls-tree", "--name-only", "v1").Trim().Replace("\n", " "), "and what a sub-feature's parent has got since");
        using var bob = TempRepo.In(work.Path);
        Check.Equal(0, bob.Repo.Store.GetRelease("v1").Conflicts.Count, "it is read from its tag");
        InOrder(bob, "in a clone of it");
    }

    public static void NestedFeaturesFollowCommitsMadeWithGit()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("Calc.cs", CalcCs), ("a.txt", "a\n"));
        r.Feature("main/part");
        r.Edit("Calc.cs", "a + b;", "checked(a + b);");
        r.Record("Checked add");
        Git(r.Dir, "checkout", "-q", "main");
        r.Write("a.txt", "b\n");
        Git(r.Dir, "commit", "-qam", "On main");
        var repo = r.Again();
        Check.Equal(1, repo.Store.GetFeature("main/part").Changes.Count, "its own work is its own");
        Check.Equal("b", Git(r.Dir, "show", "main+part:a.txt").Trim(), "its branch has what its parent got");
        Check.Equal("Update from /main", Git(r.Dir, "log", "-1", "--format=%s", "main+part").Trim(), "by a merge");
        Check.Equal("main", Git(r.Dir, "branch", "--merged", "main+part", "--format=%(refname:short)").Split('\n')[0], "that git knows of as well");

        // While its files are being edited it waits.
        repo.Switch("/main/part");
        r.Edit("Calc.cs", "a - b;", "checked(a - b);");
        var blob = Path.Combine(r.Dir, "a.txt");
        File.WriteAllText(blob, "c\n");
        var id = Git(r.Dir, "hash-object", "-w", "a.txt").Trim();
        File.WriteAllText(blob, "b\n");
        var on = Git(r.Dir, "ls-tree", "main").Replace(Git(r.Dir, "rev-parse", "main:a.txt").Trim(), id);
        var next = Git(r.Dir, "commit-tree", "-p", "main", "-m", "More", GitIn(r.Dir, on, "mktree").Trim()).Trim();
        Git(r.Dir, "update-ref", "refs/heads/main", next);
        repo = r.Again();
        Check.Equal("b\n", r.Read("a.txt"), "files are not changed under the author's hands");
        Check.Equal("Calc.cs", string.Join(" ", repo.DirtyFiles()), "the edit is as it was");
        r.Record("Checked sub");
        Check.Equal("c\n", r.Read("a.txt"), "it follows with the recording");
        Check.Contains(r.Read("Calc.cs"), "checked(a - b)", "which is in it");
        Check.Clean(r);
        InOrder(r, "after following");
    }

    public static void MergesMadeWithGitAreUnderstood()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("Calc.cs", CalcCs), ("a.txt", "1\n2\n3\n"));
        Git(r.Dir, "checkout", "-q", "-b", "a");
        r.Edit("Calc.cs", "a + b;", "checked(a + b);");
        Git(r.Dir, "commit", "-qam", "Add");
        Git(r.Dir, "checkout", "-q", "-b", "b", "main");
        r.Write("a.txt", "1\n2\n3\n4\n");
        Git(r.Dir, "commit", "-qam", "Four");
        Git(r.Dir, "merge", "-q", "--no-ff", "--no-commit", "a");
        r.Write("a.txt", "1\n2\n3\n4\n5\n");
        Git(r.Dir, "commit", "-qam", "Merge a, and five");
        var repo = r.Again();
        Check.Equal("Add | Four | Merge a, and five", string.Join(" | ", repo.Store.GetFeature("b").Changes.Select(repo.Store.GetChange).OrderBy(c => c.Intent, StringComparer.Ordinal).Select(c => c.Intent)), "both sides, and what the merge added itself");
        Check.True(repo.Store.GetFeature("b").Changes.Contains(repo.Store.GetFeature("a").Changes[0]), "the change that was merged is the same one");
        InOrder(r, "after a merge");
    }

    public static void TwoWaysToResolveTheSameConflictStayApart()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("a.txt", "one\n"));
        foreach (var (branch, text) in new[] { ("a", "two\n"), ("b", "three\n") })
        {
            Git(r.Dir, "checkout", "-q", "-b", branch, "main");
            r.Write("a.txt", text);
            Git(r.Dir, "commit", "-qam", branch);
        }
        foreach (var (branch, text) in new[] { ("c", "two and three\n"), ("d", "five\n") })
        {
            Git(r.Dir, "checkout", "-q", "-b", branch, "a");
            Check.Throws<Exception>(() => Git(r.Dir, "merge", "-q", "b"), "they conflict");
            Check.Contains(Check.Catch<CgException>(() => Repository.Open(r.Dir).Record("x")).Message, "merge is not finished", "cg waits for git");
            r.Write("a.txt", text);
            Git(r.Dir, "commit", "-qam", "Resolved in " + branch);
            r.Again();
        }
        Check.Equal("two and three|five", (r.Repo.SnapshotOf("c").Render("a.txt") + "|" + r.Repo.SnapshotOf("d").Render("a.txt")).Replace("\n", ""), "each as it was committed");
        InOrder(r, "with two resolutions of one conflict");
        var both = r.Repo.TrialRelease(new[] { "/a", "/b" });
        Check.Equal(0, both.Release.Conflicts.Count(c => c.ChangeA == "" || c.ChangeB == ""), "putting them together uses what is known");
    }

    public static void ReleasesCanLeaveOutWhatOneBeforeHad()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("Calc.cs", CalcCs), ("a.txt", "a\n"), ("b.txt", "b\n"));
        r.Feature("a");
        r.Write("a.txt", "aa\n");
        r.Record("A");
        r.Feature("b");
        r.Write("b.txt", "bb\n");
        r.Record("B");
        r.Repo.ReleaseCreate("v1", new[] { "/a", "/b" });
        r.Repo.Switch("/a");
        r.Write("a.txt", "aaa\n");
        r.Record("A again");
        r.Repo.ReleaseCreate("v2", new[] { "/b" }, "r0", latest: true);
        Check.Equal("a|bb", (Git(r.Dir, "show", "v2:a.txt") + "|" + Git(r.Dir, "show", "v2:b.txt")).Replace("\n", ""), "without /a");
        r.Repo.ReleaseCreate("v3", new[] { "/a", "/b" }, "r0", latest: true);
        Check.Equal("aaa|bb", (Git(r.Dir, "show", "v3:a.txt") + "|" + Git(r.Dir, "show", "v3:b.txt")).Replace("\n", ""), "and with it again");
        Check.Equal("Release v3,Release v2,Release v1,Start", Git(r.Dir, "log", "--format=%s", "latest").Trim().Replace("\n", ","), "one line of releases");
        Check.Equal("a b", string.Join(" ", Git(r.Dir, "branch", "--no-merged", "latest", "--format=%(refname:short)").Split('\n', StringSplitOptions.RemoveEmptyEntries)), "no feature counts as merged");

        // A feature takes up a release with git: it builds on that release from then on.
        Git(r.Dir, "merge", "-q", "--no-edit", "v3");
        var f = r.Again().Store.GetFeature("a");
        Check.Equal("v3", f.BaseRelease, "/a builds on v3");
        Check.Equal(0, f.Changes.Count, "which has all of it");
        InOrder(r, "after merging a release");
        // What builds on a later release brings what it needs of it.
        r.Feature("c");
        r.Write("a.txt", "aaa\nc\n");
        r.Record("On top of A");
        var on = r.Repo.TrialRelease(new[] { "/c" }, "r0");
        Check.Equal("aaa\nc\n|b\n", on.Snapshot.Render("a.txt") + "|" + on.Snapshot.Render("b.txt"), "with /a, on which it builds, and without /b");
        Check.Contains(string.Join(" ", on.Warnings!), "of '/a' come along", "and says so");
        r.Repo.ReleaseCreate("v4", new[] { "/b" });
        r.Repo.Undo();
        Check.True(!r.Repo.Store.HasRelease("v4") && Git(r.Dir, "tag").Trim().EndsWith("v3", StringComparison.Ordinal), "undoing a release takes its tag away");
        Check.Equal("Release v3", Git(r.Dir, "log", "-1", "--format=%s", "latest").Trim(), "and the branch goes back");
    }

    /// <summary>What a person has set for all their repositories counts where a repository says nothing else.</summary>
    public static void TheUsersSettingsComeFirstAndTheRepositorysCount()
    {
        using var folder = new TempFolder("cguser-");
        using var home = new TempFolder("cghome-");
        Directory.CreateDirectory(home.Path);
        string At(string path) => Path.Combine(folder.Path, path);
        GitRepo.Init(folder.Path);
        Directory.CreateDirectory(At("sub/cache"));
        foreach (var path in new[] { "a.txt", "b.log", "keep.log", "c.tmp", "sub/d.log", "sub/cache/e.txt" }) File.WriteAllText(At(path), "x\r\n");
        File.WriteAllText(At(".gitignore"), "!keep.log\n*.tmp\n");
        var ignores = Path.Combine(home.Path, "ignore");
        File.WriteAllText(ignores, "\uFEFF# mine\r\n*.log\r\ncache/\r\n!c.tmp\r\n");
        string Untracked(GitSettings user) => string.Join(" ", GitStore.Open(folder.Path, user).Status().Where(s => s.Untracked).Select(s => s.Path.ToString()));

        Check.Equal(".gitignore a.txt keep.log", Untracked(new([], ignores)), "the user's own list, and what the repository says against it");
        Check.Equal(".gitignore a.txt b.log keep.log sub/cache/e.txt sub/d.log", Untracked(GitSettings.None), "a server works for nobody in particular");
        Check.Equal(Untracked(GitSettings.None), Untracked(new([], Path.Combine(home.Path, "none"))), "one that is not there");
        File.WriteAllBytes(ignores, [(byte)'*', (byte)'\n', 0xff, 0xfe]);
        Check.Equal(Untracked(GitSettings.None), Untracked(new([], ignores)), "one that cannot be read does not stop anything");

        // Line endings: as the user has it, until the repository says something else.
        var found = new List<GitConfigEntry>();
        Check.Throws<InvalidDataException>(() => GitConfigReader.Parse("[core]\n\tautocrlf = true\n[user\n\tname = Eve\n", found), "a mistake");
        Check.Equal("autocrlf=true", string.Join(" ", found.Select(e => $"{e.Name}={e.Value}")), "what stands before it counts");
        string Stored()
        {
            var store = GitStore.Open(folder.Path, new(found, null));
            store.StageAll();
            var id = store.ReadIndex().Single(e => e.Path.ToString() == "a.txt").File.Id;
            using var o = store.ReadObject(id);
            return System.Text.Encoding.UTF8.GetString(o.Bytes());
        }
        Check.Equal("x\n", Stored(), "stored without CR");
        GitStore.Open(folder.Path).SetConfigValues("core", null, "autocrlf", ["false"]);
        File.WriteAllText(At("a.txt"), "y\r\n");
        Check.Equal("y\r\n", Stored(), "the repository's own setting counts");
    }

    public static void FilesThatAreNotCodeAreVersioned()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("a.txt", "a\n"), (".gitignore", "*.log\n/out/\n!keep.log\n"), ("x.log", "no\n"), ("keep.log", "yes\n"), ("out/o.txt", "no\n"), ("sub/out/o.txt", "yes\n"));
        Check.Equal(".gitignore a.txt keep.log sub/out/o.txt", string.Join(" ", r.Repo.ReadDisk().Keys), "git's own rules say what is ignored");
        byte[] Image(int seed) { var b = new byte[5000]; new Random(seed).NextBytes(b); b[3] = 0; return b; }
        r.WriteBytes("img.png", Image(1));
        r.Write("run.sh", "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(r.Dir, "run.sh"), (UnixFileMode)0x1ED);
            File.CreateSymbolicLink(Path.Combine(r.Dir, "link"), "a.txt");
        }
        r.Record("An image");
        r.Repo.ReleaseCreate("v0", new[] { "/main" });
        r.Feature("x");
        r.WriteBytes("img.png", Image(2));
        r.Record("Another image");
        r.Feature("y");
        r.Write("a.txt", "b\n");
        r.Record("Text");
        Check.True(File.ReadAllBytes(Path.Combine(r.Dir, "img.png")).SequenceEqual(Image(1)), "each feature has its own files");
        var release = r.Repo.ReleaseCreate("v1", new[] { "/x", "/y" });
        Check.Equal(0, release.Release.Conflicts.Count, "no conflict");
        Git(r.Dir, "checkout", "-q", "v1");
        Check.True(File.ReadAllBytes(Path.Combine(r.Dir, "img.png")).SequenceEqual(Image(2)), "the image is whole in the release");
        if (!OperatingSystem.IsWindows())
        {
            Check.True(File.GetUnixFileMode(Path.Combine(r.Dir, "run.sh")).HasFlag(UnixFileMode.UserExecute), "what could be run still can");
            Check.Equal("a.txt", new FileInfo(Path.Combine(r.Dir, "link")).LinkTarget!, "a link is a link");
        }
        Git(r.Dir, "checkout", "-q", "x");

        // Two that changed the same image cannot be put together.
        r.Again().FeatureNew("/z", "v0");
        r.Repo.Switch("/z");
        r.WriteBytes("img.png", Image(3));
        r.Record("A third image");
        Check.Equal("img.png", r.Repo.TrialRelease(new[] { "/x", "/z" }, "v0").Release.Conflicts.Single().Path, "that is a conflict");
        InOrder(r, "with files that are not code");
    }

    public static void LineEndingsAreGitsBusiness()
    {
        if (NoGit()) return;
        using var folder = new TempFolder("cgcrlf-");
        Git(null, "init", "-q", "-b", "main", folder.Path);
        Git(folder.Path, "config", "core.autocrlf", "true");
        File.WriteAllText(Path.Combine(folder.Path, "Calc.cs"), CalcCs.Replace("\n", "\r\n"));
        Git(folder.Path, "add", ".");
        Git(folder.Path, "commit", "-qm", "Start");
        using var r = TempRepo.In(folder.Path);
        Check.Equal(0, r.Repo.DirtyFiles().Count, "not an edit");
        r.Feature("x");
        r.Edit("Calc.cs", "a + b;", "checked(a + b);");
        Check.Equal(1, r.Record("Checked").Changes.Count, "one method, not every line");
        r.Repo.Switch("/main");
        r.Repo.Switch("/x");
        Check.Contains(r.Read("Calc.cs"), "checked(a + b);\r\n", "in the folder as the user has them");
        Check.NotContains(Git(folder.Path, "show", "x:Calc.cs"), "\r", "in the repository without");
        Check.Equal("", Git(folder.Path, "status", "--porcelain"), "and git agrees");
    }

    public static void HistoryIsSearchedNoFurtherThanNeeded()
    {
        if (NoGit()) return;
        using var folder = new TempFolder("cghistory-");
        Git(null, "init", "-q", "-b", "main", folder.Path);
        var random = new Random(3);
        var all = new List<string>();
        var (tree, time) = (Git(folder.Path, "write-tree").Trim(), 1700000000);
        var git = GitRepo.Open(folder.Path);
        for (var i = 0; i < 400; i++)
        {
            var parents = i == 0 ? new List<string>() : Enumerable.Range(0, random.Next(6) == 0 ? 3 : random.Next(3) == 0 ? 2 : 1).Select(_ => all[Math.Max(0, i - 1 - random.Next(12))]).Distinct().ToList();
            all.Add(git.WriteCommit(tree, parents, "c" + i, "t", DateTimeOffset.FromUnixTimeSeconds(time += random.Next(3) == 0 ? -50 : 100)));
        }
        git.Move(all.TakeLast(12).Select((c, i) => ("t" + i, (string?)null, (string?)c)), "test");
        for (var indexed = 0; indexed < 2; indexed++)
        {
            if (indexed == 1) { git.IndexHistory(); Git(folder.Path, "commit-graph", "verify"); }
            for (var n = 0; n < 60; n++)
            {
                var (a, b) = (all[random.Next(all.Count)], all[random.Next(all.Count)]);
                var expected = Git(folder.Path, "merge-base", "--all", a, b).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                Check.True(expected.Contains(git.Split(a, b)), $"where {a[..7]} and {b[..7]} split{(indexed == 1 ? ", with git's index" : "")}");
                Check.Equal(expected.Contains(a), git.IsAncestor(a, b), "which comes first");
            }
        }
    }

    private static string GitIn(string cwd, string input, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false, WorkingDirectory = cwd };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.StandardInput.Write(input);
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output;
    }

    /// <summary>
    /// Renaming a feature moves its sub-features, the current feature, pulls from it and its
    /// branch; deleting one is refused while it holds the current feature, has sub-features (without
    /// -r) or the only copy of recorded work (without --force), and its branch goes with it.
    /// </summary>
    public static void Features_can_be_renamed_and_deleted()
    {
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        string Branches() => string.Join(" ", alice.Repo.Git.Branches().Keys.Order(StringComparer.Ordinal));
        alice.Feature("main/F1");
        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("checked add");
        alice.Feature("main/F1/Sub");
        alice.Edit("Calc.cs", "a - b;", "checked(a - b);");
        alice.Record("checked sub");
        alice.Feature("Other", switchTo: false);
        alice.Repo.Pull("/main/F1", "Add", null, "/Other", false);
        Check.Equal("Other main main+F1 main+F1+Sub", Branches(), "each is a branch");

        // Rename.
        Check.Throws<CgException>(() => alice.Repo.FeatureRename("/main/F1", "x/y"), "only the last part can change");
        var r = alice.Repo.FeatureRename("/main/F1", "Fast");
        Check.Equal("main/Fast", r.To, "renamed");
        Check.True(alice.Repo.Store.HasFeature("main/Fast/Sub") && !alice.Repo.Store.HasFeature("main/F1"), "the sub-feature moved with it");
        Check.Equal("main/Fast/Sub", alice.Repo.Head, "and the current feature");
        Check.Clean(alice);
        Check.True(alice.Repo.Store.GetFeature("Other").Pulls.All(p => p.From == "main/Fast"), "pulls name the new feature");
        Check.Equal("Other main main+Fast main+Fast+Sub", Branches(), "the branches have the new name");
        Check.Equal("main+Fast+Sub", alice.Repo.Git.HeadBranch!, "and git is on it");

        // Delete.
        Check.Throws<CgException>(() => alice.Repo.FeatureDelete("/main/Fast"), "not while it holds the current feature");
        alice.Repo.Switch("/main");
        Check.Throws<CgException>(() => alice.Repo.FeatureDelete("/main/Fast"), "not with sub-features, without -r");
        var e = Check.Catch<CgException>(() => alice.Repo.FeatureDelete("/main/Fast", recursive: true));
        Check.Contains(e.Message, "in no release and no other feature", "not when it is the only copy of recorded work");
        var d = alice.Repo.FeatureDelete("/main/Fast", recursive: true, force: true);
        Check.Equal(2, d.Deleted.Count, "deleted with its sub-feature");
        Check.True(!alice.Repo.Store.HasFeature("main/Fast"), "gone");
        alice.Repo.Undo();
        Check.True(alice.Repo.Store.HasFeature("main/Fast/Sub"), "undo brings it back");
        alice.Repo.FeatureDelete("/main/Fast", recursive: true, force: true);
        Check.Equal("Other main", Branches(), "their branches are gone");
    }

    /// <summary>
    /// Partial classes, repeated extensions and reassigned variables share a name but are separate
    /// units: removing or re-adding one must not shift identities onto its namesakes or link them.
    /// </summary>
    public static void Same_named_siblings_stay_separate()
    {
        const string text = "partial class A\n{\n    void One() { }\n}\n\npartial class A\n{\n    void Two() { }\n}\n\npartial class A\n{\n    void Three() { }\n}\n";
        using var r = new TempRepo(("A.cs", text));
        Check.Equal(3, r.Repo.SnapshotOf(r.Repo.Head).Units.Values.Count(u => u.Kind == "class"), "three classes on import");
        var lines = text.Split('\n');
        foreach (var (from, to) in new[] { (0, 4), (5, 9), (10, 14) })
        {
            r.Write("A.cs", string.Join("\n", lines.Where((_, i) => i < from || i > to)));
            r.Record("remove");
            Check.True(r.Repo.DirtyFiles().Count == 0, $"drift after removing lines {from + 1}-{to + 1}");
            r.Write("A.cs", text);
            r.Record("restore");
            Check.True(r.Repo.DirtyFiles().Count == 0, $"drift after restoring lines {from + 1}-{to + 1}");
        }
        var log = r.Repo.SnapshotOf(r.Repo.Head);
        Check.Equal(3, log.Units.Values.Count(u => u.Kind == "class"), "still three classes");
    }

    public static void Outline_parser_ignores_braces_and_keywords_in_strings_and_comments()
    {
        var text = "class C\n{\n    // void Fake() {\n    string s = \"void Fake2() {\";\n    /* } */\n    void Real() { }\n}\n";
        var f = UnitExtractor.Parse("x.cs", text, LanguageRegistry.Default);
        // Comment-only lines directly above a declaration belong to it.
        Check.Equal("class C  1-7\n  field s  3-4\n  method Real  5-6", Outline(f), "outline");
        Check.True(!f.Identifiers.Any(i => i.Text.StartsWith("Fake")), "no identifiers from strings or comments");
    }

    public static void Releases_are_fixed_and_exportable()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) + 1;");
        r.Record("edit");
        var rel = r.Repo.ReleaseCreate("r1", new[] { "A" });
        var outDir = Path.Combine(r.Dir, "..", Path.GetFileName(r.Dir) + "-out");
        r.Repo.Export("r1", outDir);
        Check.Equal(rel.Snapshot.Render("Invoice.cs"), File.ReadAllText(Path.Combine(outDir, "Invoice.cs")), "exported file");
        var again = r.Repo.TrialRelease(new[] { "A" }, "r0");
        Check.True(rel.Snapshot.Hashes().SequenceEqual(again.Snapshot.Hashes()), "same composition, same files");
        Directory.Delete(outDir, true);
    }

    // ---- resolver --------------------------------------------------------------------------------------------

    /// <summary>
    /// Each folder in ResolveSamples is a small project in one language. A line ending in a comment
    /// "=> Order.refund, settle?" must link to exactly those functions and values ('?': as a guess);
    /// "=> none" to none. Links to types and constructors on the line are not compared.
    /// </summary>
    private static List<string> CheckSample(string dir)
    {
        var language = Path.GetFileName(dir);
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => CodeMap.Read(Path.GetRelativePath(dir, f).Replace('\\', '/'), File.ReadAllText(f), LanguageRegistry.Default)).ToList();
        var map = CodeMap.Build(files);
        var problems = files.Where(f => f.HasSyntaxErrors).Select(f => $"{language}/{f.Path}: did not parse").ToList();
        var lines = 0;
        foreach (var f in files)
            for (var l = 0; l < f.Lines.Count; l++)
            {
                var at = f.Lines[l].LastIndexOf(" => ", StringComparison.Ordinal);
                if (at < 0 || !(f.Lines[l][..at].EndsWith("//") || f.Lines[l][..at].EndsWith('#') || f.Lines[l][..at].EndsWith("--") || f.Lines[l][..at].EndsWith("/*") || f.Lines[l][..at].EndsWith("@*"))) continue;
                lines++;
                var want = f.Lines[l][(at + 4)..].Replace("-->", "").Replace("*/}", "").Replace("*/", "").Replace("*@", "").Trim().Split(',', StringSplitOptions.TrimEntries).Where(x => x != "none").OrderBy(x => x, StringComparer.Ordinal).ToList();
                var got = map.Uses.Where(u => u.FromFile == f.Path && u.Line == l && u.Why != "overrides or implements it" && (u.To.Role != Role.Type || u.To.IsFile || language == "sql") && u.To.Kind is not ("constructor" or "init") && u.To.Name is not ("__init__" or "initialize" or "constructor" or "__construct"))
                    .GroupBy(u => language == "sql" && u.To.Namespace.Length > 0 ? u.To.Namespace + "." + u.To.Name : u.To.Label).Select(g => g.Key + (g.Any(u => u.Sure) ? "" : "?")).OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (!want.SequenceEqual(got)) problems.Add($"{language}/{f.Path}:{l + 1}: want [{string.Join(", ", want)}], got [{string.Join(", ", got)}]   {f.Lines[l][..at].Trim()}");
            }
        if (lines == 0) problems.Add($"{language}: no lines to check");
        return problems;
    }

    public static void ResolverFollowsCodeInEveryLanguage()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "ResolveSamples");
        var only = Environment.GetEnvironmentVariable("CG_LANG");
        var dirs = Directory.GetDirectories(root).ToDictionary(d => Path.GetFileName(d));
        var problems = new List<string>();
        foreach (var lang in LanguageRegistry.Default.All)
        {
            if (!string.IsNullOrEmpty(only) && lang.Name != only) continue;
            if (dirs.TryGetValue(lang.Name, out var dir)) problems.AddRange(CheckSample(dir));
            else problems.Add($"{lang.Name}: no sample");
        }
        Check.True(problems.Count == 0, $"{problems.Count} lines differ\n      " + string.Join("\n      ", problems));
    }

    private static CodeMap MapOf(params (string Path, string Text)[] files)
        => CodeMap.Of(files.Select(f => KeyValuePair.Create(f.Path, f.Text)), LanguageRegistry.Default);

    private static string Uses(CodeMap map, string file, int line)
        => string.Join(", ", map.Uses.Where(u => u.FromFile == file && u.Line == line - 1 && !u.Why.StartsWith("overrides", StringComparison.Ordinal))
            .Select(u => u.To.Label + (u.Sure ? "" : "?")).Distinct().OrderBy(x => x, StringComparer.Ordinal));

    /// <summary>Go test files that import their own package with a dot once made every lookup visit the folder again and again.</summary>
    public static void ResolverDoesNotRevisitModules()
    {
        var files = new List<(string, string)> { ("shop/order.go", "package shop\n\ntype Order struct{}\n\nfunc (o *Order) Refund() {}\n") };
        for (var i = 0; i < 40; i++)
            files.Add(($"shop/order{i}_test.go", $"package shop_test\n\nimport . \"example.com/shop\"\n\nfunc Test{i}(o *Order, m missing{i}) {{\n\to.Refund()\n}}\n"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var map = MapOf(files.ToArray());
        Check.True(clock.Elapsed < TimeSpan.FromSeconds(20), $"took {clock.Elapsed}");
        Check.Equal("Order.Refund", Uses(map, "shop/order7_test.go", 6), "use through a dot import");

        // Modules that pass each other's names on in a circle.
        map = MapOf(("a.js", "export * from './b'\nexport class Order { refund() {} }\n"), ("b.js", "export * from './a'\n"),
            ("use.js", "import { Order, Missing } from './b'\nfunction run() {\n  new Order().refund()\n  new Missing().refund2()\n}\n"));
        Check.Equal("Order, Order.refund", Uses(map, "use.js", 3), "use through a circle of modules");
    }

    /// <summary>Names the language or its library provides are not taken for the project's, and nothing real goes with them.</summary>
    public static void LibraryNamesAreNotTheProjects()
    {
        string Open(CodeMap map, string file) => string.Join(" ", map.Loose.Where(l => l.FromFile == file).Select(l => l.Name).Distinct().OrderBy(x => x, StringComparer.Ordinal));

        var map = MapOf(("order.py", "class Order:\n    def open(self): pass\n    def stdout(self): pass\n    def lines(self): pass\n    def split(self): pass\n    def refund(self): pass\n"),
            ("use.py", "import sys\nimport shoptools\n\n\ndef run(path, value):\n    f = open(path)\n    f.lines()\n    sys.stdout.lines()\n    shoptools.refund(path)\n    ' a '.strip().split()\n    if path: return\n\n\ndef pay(value):\n    value.refund()\n"));
        Check.Equal("refund", Open(map, "use.py"), "Python: only the value nothing is known of");
        map = MapOf(("order.py", "class Order(Exception):\n    def refund(self): pass\n"),
            ("use.py", "import sys\nfrom order import Order\n\n\ndef run():\n    if isinstance(sys.last_value, (Order, ValueError)):\n        sys.last_value.refund()\n    sys.refund()\n\n\ndef stop():\n    sys.refund()\n"));
        Check.Equal("run", string.Join(" ", map.Loose.Where(l => l.Name == "refund").Select(l => l.From.Name)), "Python: open only where the code tests for the project's type");

        map = MapOf(("orders/pay.js", "exports.config = { require: 1, resolve: 2 }\nclass Till { stringify() {} parse() {} }\nexports.Till = Till\n"),
            ("use.js", "const path = require('path')\nconst pay = require('@app/orders/pay2')\n\nfunction run(x) {\n  path.resolve(x)\n  JSON.stringify(x)\n  const { parse } = pay\n  return pay.parse(x)\n}\n"));
        Check.Equal("parse", Open(map, "use.js"), "JavaScript: an import that can be a short form for a folder of the project stays open");

        map = MapOf(("shop/order.go", "package shop\n\ntype Order struct{}\n\nfunc (o *Order) String() string { return \"\" }\n\nfunc (o *Order) Len() int { return 0 }\n\ntype Bag struct{ n int }\n\nfunc (b *Bag) Size(o *Order) int {\n\tif b := o.Len(); b > 0 {\n\t\treturn b\n\t}\n\treturn b.n\n}\n"),
            ("use/use.go", "package use\n\nimport \"strings\"\n\nfunc run(v any) string {\n\tvar b strings.Builder\n\t_ = b.Len()\n\treturn b.String()\n}\n"));
        Check.Equal("", Open(map, "use/use.go"), "Go: a type of the library");
        Check.Equal("Bag.n", Uses(map, "shop/order.go", 15), "Go: a variable of an if ends with its block");

        map = MapOf(("Shop/Order.java", "package shop;\n\nclass Order {\n    String getName() { return \"\"; }\n    int length() { return 0; }\n    void add(Order o) { }\n}\n"),
            ("Shop/Use.java", "package shop;\n\nimport java.util.List;\n\nclass Use {\n    void run(List<Order> orders, Object any) {\n        any.getClass().getName().length();\n        orders.add(null);\n        java.io.File.separator.length();\n    }\n}\n"));
        Check.Equal("", Open(map, "Shop/Use.java"), "Java: what any object's class gives, and a list of orders");

        map = MapOf(("src/Order.php", "<?php\nnamespace Shop;\n\nclass Order extends \\Exception implements Payable\n{\n    public function __construct(public int $total, public string $note = '') {}\n\n    public function getLimit(): int { return 1; }\n}\n"),
            ("src/Use.php", "<?php\nnamespace Shop;\n\nuse Throwable;\n\nclass Use_\n{\n    private Throwable $last;\n\n    public function run(): int\n    {\n        $o = new Order(total: 3, note: 'x');\n        if ($this->last instanceof Order) return $this->last->getLimit();\n        return 0;\n    }\n}\n"));
        Check.Equal("Order, Order.__construct, Order.note, Order.total", Uses(map, "src/Use.php", 12), "PHP: named arguments that are properties");
        Check.True(map.Links.Any(l => l.To.Name == "getLimit") || Open(map, "src/Use.php").Contains("getLimit"), "PHP: a value the code tests for one of the project's types");

        map = MapOf(("Order.cs", "using System.Collections.Generic;\n\nclass Order { public int Total; public string Name; }\n\nclass Use\n{\n    int Run(Dictionary<int, Order> all)\n    {\n        if (all.TryGetValue(1, out var found)) return found.Total;\n        return 0;\n    }\n}\n"));
        Check.Equal("Order.Total", Uses(map, "Order.cs", 9), "C#: what a dictionary gives out");

        map = MapOf(("Order.cs", "record Order { public bool Paid; public string Name; }\nclass Shop { public Order Last; }\nclass Use\n{\n    void Last(int a) { }\n    bool Paid(int a) => false;\n    Order Run(Shop s, Order o)\n    {\n        var r = s;\n        if (o.Name is var word && r.Last == null) return o;\n        return o with { Paid = true };\n    }\n}\n"));
        Check.Equal("Order.Name, Shop.Last", Uses(map, "Order.cs", 10), "C#: after 'is var word' the condition goes on");
        Check.Equal("Order.Paid", Uses(map, "Order.cs", 11), "C#: what 'with' sets belongs to the value");

        map = MapOf(("base.js", "exports.colors = { red: 1 }\nfunction paint(x) {\n  return exports.colors[x]\n}\n"));
        Check.Equal("colors", Uses(map, "base.js", 3), "JavaScript: what the file itself gives out");
    }

    /// <summary>A .h file is read as C++ when it holds C++; a C struct is found through a typedef in another header.</summary>
    public static void ResolverReadsHeaders()
    {
        var map = MapOf(("order.h", "class SHOP_API Order {\npublic:\n    void refund();\n};\n"), ("use.cpp", "#include \"order.h\"\n\nvoid run(Order& order) {\n    order.refund();\n}\n"));
        Check.Equal("Order.refund", Uses(map, "use.cpp", 4), "C++ in a .h file, with an export macro");
        map = MapOf(("api.h", "typedef struct order order;\n"), ("order.h", "#include \"api.h\"\nstruct order {\n    union {\n        int cents;\n    } u;\n    int total;\n};\n"),
            ("use.c", "#include \"order.h\"\n\nint run(order *o)\n{\n    return o->total + o->u.cents;\n}\n"));
        Check.Equal("order.total, order.u, order.u.cents", Uses(map, "use.c", 5), "fields through a typedef");
    }

    /// <summary>Kotlin: a class without a body does not take in the class after it.</summary>
    public static void KotlinClassWithoutBody()
    {
        var parsed = UnitExtractor.Parse("a.kt", "class Rush : Order(1)\n\nclass Ticket : Paper(),\n    Printable {\n    fun cancel() {}\n}\n", LanguageRegistry.Default);
        Check.Equal("Rush 1-1, Ticket 3-6", string.Join(", ", parsed.Root.Children.Select(c => $"{c.Name} {c.StartLine + 1}-{c.EndLine + 1}")), "units");
    }

    public static void Byte_order_mark_is_not_code()
    {
        foreach (var (path, text, want) in new[]
        {
            ("a.cs", "// Copyright\n\nnamespace Shop\n{\n    class Order\n    {\n        void Pay() { }\n    }\n}\n", "Shop 3-9"),
            ("a.py", "class Order:\n    def pay(self):\n        pass\n\ndef total():\n    pass\n", "Order 1-3, total 5-6"),
            ("a.js", "function pay() {\n}\n", "pay 1-2"),
        })
        {
            var parsed = UnitExtractor.Parse(path, "\uFEFF" + text, LanguageRegistry.Default);
            Check.Equal(want, string.Join(", ", parsed.Root.Children.Select(c => $"{c.Name} {c.StartLine + 1}-{c.EndLine + 1}")), path);
            Check.True(!parsed.HasSyntaxErrors, path + " is balanced");
        }
    }

    public static void ResolverSeparatesTypesByArity()
    {
        var map = MapOf(("a.cs", "class Option\n{\n    public int Name;\n}\n"), ("b.cs", "class Option<T>\n{\n    public T Value2;\n}\n"),
            ("use.cs", "class Use\n{\n    void Run(Option plain, Option<Order> generic)\n    {\n        generic.Value2.Total2 = 1;\n    }\n}\nclass Order\n{\n    public int Total2;\n}\n"));
        Check.Equal("Option.Value2, Order.Total2", Uses(map, "use.cs", 5), "through a type argument");
        Check.Equal(2, map.Find("Option").Count, "two types");
        Check.Equal("b.cs", map.Find("Option.Value2")[0].File, "file of the generic one");
    }

    // ---- what a recording depends on --------------------------------------------------------------------------

    /// <summary>The reasons a change of the last recording gives, by the summary of what it depends on.</summary>
    private static string Needs(TempRepo r, Repository.RecordResult recorded, string summary)
    {
        var c = recorded.Changes.Single(x => x.Summary == summary);
        return string.Join("; ", c.Deps.Where(d => d.IsSymbolic).Select(d => $"{r.Repo.Store.GetChange(d.On).Summary} <- {d.Reason}").OrderBy(x => x, StringComparer.Ordinal));
    }

    private static string Class(string head, params string[] members)
        => head + "namespace Site;\n\npublic class Cta\n{\n" + string.Join("\n\n", members.Select(m => "    " + m)) + "\n}\n";

    /// <summary>B then C on CTA; Carousel takes only C. What does it get?</summary>
    private static string TakeOnlyC(string? start, string b, string c)
    {
        using var r = start != null ? new TempRepo(("Cta.cs", start)) : new TempRepo(("Site.txt", "site\n"));
        r.Repo.FeatureNew("/main/CTA");
        r.Repo.FeatureNew("/main/Carousel");
        r.Repo.Switch("/main/CTA");
        r.Write("Cta.cs", b);
        r.Record("B");
        r.Write("Cta.cs", c);
        var forC = r.Record("C");
        r.Repo.Switch("/main/Carousel");
        r.Repo.Pull("/main/CTA", null, forC.Changes.Select(x => x.Id).ToList());
        return r.Read("Cta.cs");
    }

    public static void Publishing_takes_from_an_earlier_commit_only_what_is_needed()
    {
        const string text = "public string BannerText { get; set; } = \"b\";", banner = "public string ForBanner() => BannerText;", only = "public int BannerOnly() => 1;";
        var independent = TakeOnlyC(null, Class("", text, banner), Class("", text, banner, "public string ForCarousel() => \"c\";"));
        Check.Contains(independent, "class Cta", "the class itself");
        Check.Contains(independent, "ForCarousel", "C's method");
        Check.NotContains(independent, "Banner", "B's members");

        var calls = TakeOnlyC(null, Class("", text, banner, only), Class("", text, banner, only, "public string ForCarousel() => ForBanner() + 1;"));
        Check.Contains(calls, "string ForBanner()", "the method C calls");
        Check.Contains(calls, "BannerText {", "and what that uses");
        Check.NotContains(calls, "BannerOnly", "what nothing needs");

        var edits = TakeOnlyC(null, Class("", only, "public string ForCarousel() => \"b\";"), Class("", only, "public string ForCarousel() => \"b\" + \"c\";"));
        Check.Contains(edits, "\"b\" + \"c\"", "C's edit of a method B added");
        Check.NotContains(edits, "BannerOnly", "B's other method");

        const string render = "public string Render(string t) => t;", styled = "public string Render(string t, string style) => t + style;", upper = "public string Render(string t) => t.ToUpper();";
        var signature = TakeOnlyC(Class("", render), Class("", styled, only), Class("", styled, only, "public string ForCarousel() => Render(\"x\", \"wide\");"));
        Check.Contains(signature, "Render(string t, string style)", "the signature C was written against");
        Check.NotContains(signature, "BannerOnly", "B's other method");

        var body = TakeOnlyC(Class("", render), Class("", upper), Class("", upper, "public string ForCarousel() => Render(\"x\");"));
        Check.Contains(body, "ToUpper", "the body C was written against");

        const string builder = "public string ForBanner() => new StringBuilder(\"b\").ToString();";
        var import = TakeOnlyC(Class("", render), Class("using System.Text;\n\n", render, builder), Class("using System.Text;\n\n", render, builder, "public string ForCarousel() => new StringBuilder(\"c\").ToString();"));
        Check.Contains(import, "using System.Text;", "the using C needs");
        Check.NotContains(import, "ForBanner", "B's method");
    }

    public static void A_pulled_class_is_whole()
    {
        using var r = new TempRepo(("a.txt", "x\n"));
        r.Feature("All", false);
        r.Feature("Part", false);
        r.Repo.Switch("/All");
        r.Write("Text/Lines.cs", "namespace Shop.Text;\n\npublic static class Lines\n{\n    public static int Count2(string s) => s.Length;\n}\n");
        r.Write("Shape.cs", "using Shop.Text;\n\nnamespace Shop;\n\npublic abstract class Shape\n{\n    public abstract int Area();\n}\n\n" +
            "public class Square : Shape, IDisposable\n{\n    private readonly int _side;\n\n    public Square(int side) { _side = side; }\n\n    public override int Area() => _side * _side;\n\n    public void Dispose() { }\n}\n");
        r.Write("Use.cs", "namespace Shop;\n\npublic class Use\n{\n    public Shape Make() => new Square(2);\n\n    public int Other() => 1;\n}\n");
        r.Record("all of it");
        r.Repo.Switch("/Part");
        r.Repo.Pull("/All", "Make", null);
        var shape = r.Read("Shape.cs");
        Check.Contains(shape, "Square(int side)", "its constructor");
        Check.Contains(shape, "override int Area()", "what its base class asks for");
        Check.Contains(shape, "void Dispose()", "what an outside interface asks for");
        Check.Contains(r.Read("Text/Lines.cs"), "namespace Shop.Text;", "the namespace a using line opens");
        Check.NotContains(r.Read("Text/Lines.cs"), "Count2", "but nothing in it");
        Check.NotContains(r.Read("Use.cs"), "Other", "nor what nobody asked for");
    }

    public static void Imports_come_along_only_when_used()
    {
        using var r = new TempRepo(("pay.py", "def total():\n    return 1\n"), ("cart.js", "function total() {\n  return 1\n}\n"));
        r.Write("pay.py", "import json\nfrom decimal import Decimal\n\ndef total():\n    return 1\n");
        r.Write("cart.js", "const fs = require('fs')\n\nfunction total() {\n  return 1\n}\n");
        r.Record("imports");
        r.Write("pay.py", "import json\nfrom decimal import Decimal\n\ndef total():\n    return 1\n\ndef save():\n    return json.dumps(1)\n\ndef plain():\n    return 2\n");
        r.Write("cart.js", "const fs = require('fs')\n\nfunction total() {\n  return 1\n}\n\nfunction save() {\n  return fs.sync()\n}\n\nfunction plain() {\n  return 2\n}\n");
        var done = r.Record("use them");
        var saves = done.Changes.Where(c => c.Summary == "add function save").SelectMany(c => c.Deps).Where(d => d.IsSymbolic).Select(d => d.Reason).OrderBy(x => x, StringComparer.Ordinal);
        Check.Contains(string.Join("; ", saves), "uses 'import json'", "python");
        Check.NotContains(string.Join("; ", saves), "Decimal", "an import it does not use");
        Check.Contains(string.Join("; ", saves), "uses 'fs'", "javascript");
        Check.Equal(0, done.Changes.Where(c => c.Summary == "add function plain").SelectMany(c => c.Deps).Count(d => d.IsSymbolic), "a function that uses no import");
    }

    public static void Recording_depends_on_the_method_really_called()
    {
        using var r = new TempRepo(("a.cs", "class Order\n{\n    public void Save() { }\n}\n"), ("b.cs", "class Report\n{\n    public void Save() { }\n}\n"), ("c.cs", "enum Kind\n{\n    Small,\n    Large,\n}\n"));
        r.Write("a.cs", "class Order\n{\n    public void Save() { int order; }\n}\n");
        r.Record("edit Order.Save");
        r.Write("b.cs", "class Report\n{\n    public void Save() { int report; }\n}\n");
        r.Record("edit Report.Save");
        r.Write("c.cs", "enum Kind\n{\n    Small,\n    Large,\n    Huge,\n}\n");
        var huge = r.Record("add Huge").Changes.Single().Id;
        r.Write("use.cs", "class Use\n{\n    void Known(Order o) { o.Save(); }\n\n    void Unknown(dynamic x) { x.Save(); }\n\n    Kind Old() => Kind.Small;\n\n    Kind New() => Kind.Huge;\n}\n");
        var done = r.Record("use both");
        var orderSave = r.Repo.Store.AllChanges().Single(c => c.Intent == "edit Order.Save").Id;
        var reportSave = r.Repo.Store.AllChanges().Single(c => c.Intent == "edit Report.Save").Id;
        Change By(string name) => done.Changes.Single(c => c.Summary == "add method " + name);
        Check.True(By("Known").DependencyIds.Contains(orderSave), "the edit of the Save it calls");
        Check.True(!By("Known").DependencyIds.Contains(reportSave), "not the other Save");
        Check.True(By("Known").Deps.Where(d => d.IsSymbolic).All(d => d.Basis == DependencyBasis.Resolved), "all certain");
        Check.Equal(2, By("Unknown").Deps.Count(d => d.Basis == DependencyBasis.Name && d.Reason == "uses 'Save' (by name)"), "both when the type is not known");
        Check.True(!By("Old").DependencyIds.Contains(huge), "an old constant does not need the new one");
        Check.True(By("New").DependencyIds.Contains(huge), "the new constant");
    }

    public static void Notices_name_the_feature_that_uses_that_very_method()
    {
        using var r = new TempRepo(("a.cs", "class Order\n{\n    public void Save() { }\n}\n"), ("b.cs", "class Report\n{\n    public void Save() { }\n}\n"));
        r.Repo.FeatureNew("/Orders");
        r.Repo.FeatureNew("/Edit");
        r.Repo.Switch("/Orders");
        r.Write("use.cs", "class Use\n{\n    void Pay(Order o) { o.Save(); }\n}\n");
        r.Record("uses Order.Save");
        r.Repo.Switch("/Edit");
        r.Write("b.cs", "class Report\n{\n    public void Save() { int x; }\n}\n");
        Check.Equal("", string.Join(",", r.Record("edit Report.Save").Notified), "no notice for another class's Save");
        r.Write("a.cs", "class Order\n{\n    public void Save() { int x; }\n}\n");
        Check.Contains(string.Join(",", r.Record("edit Order.Save").Notified), "Orders: method Save", "a notice for the one it uses");
    }

    public static void Declared_needs_travel_and_are_checked()
    {
        using var r = new TempRepo(("app.cs", "class Checkout\n{\n    public void Pay() { }\n}\n"));
        r.Repo.FeatureNew("/Shop", null);
        r.Repo.FeatureNew("/Live", null);
        r.Repo.Switch("/Shop");
        r.Write("db/orders.sql", "CREATE TABLE Orders (\n  Id int\n);\n");
        r.Record("table");
        r.Write("db/audit.sql", "CREATE TABLE Audit (\n  Id int\n);\n");
        r.Record("audit");

        r.Write("app.cs", "class Checkout\n{\n    public void Pay() { Run(\"select * from Orders\"); }\n\n    public void Close() { }\n}\n");
        Check.Contains(Check.Catch<CgException>(() => r.Repo.Record("x", "test", new[] { "Nothing: at all" })).Message, "nothing is called 'Nothing'", "a target that is not there");
        Check.Contains(Check.Catch<CgException>(() => r.Repo.Record("x", "test", new[] { "Orders -> Audit" })).Message, "not edited in this recording", "a user that is not edited");
        Check.True(r.Repo.Status().Pending.Count > 0, "nothing was recorded by the failures");

        var done = r.Repo.Record("pay reads orders", "test", new[] { "Checkout.Pay -> Orders: reads it" });
        Check.Equal("add table Orders <- declared: table Orders, reads it", Needs(r, done, "edit method Pay"), "the declared need");
        Check.Equal("", Needs(r, done, "add method Close"), "only for the method named");

        r.Repo.Switch("/Live");
        r.Repo.Pull("/Shop", "Pay", null);
        Check.True(File.Exists(Path.Combine(r.Dir, "db/orders.sql")), "the table came along");
        Check.True(!File.Exists(Path.Combine(r.Dir, "db/audit.sql")), "the other did not");

        r.Repo.Switch("/Shop");
        r.Write("db/orders.sql", "CREATE TABLE Purchases (\n  Id int\n);\n");
        Check.Contains(string.Join(";", r.Record("rename").Stale), "needs table Orders, which is now called 'Purchases'", "a renamed target");
        File.Delete(Path.Combine(r.Dir, "db/orders.sql"));
        Check.Contains(string.Join(";", r.Record("drop").Stale), "needs table Orders, which was removed", "a removed target");
    }

    // ---- safety -----------------------------------------------------------------------------------------------

    public static void Init_refuses_places_that_are_a_mistake()
    {
        var root = Path.Combine(Path.GetTempPath(), "cgtest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string At(params string[] parts) { var p = Path.Combine(parts.Prepend(root).ToArray()); Directory.CreateDirectory(p); return p; }
            GitRepo.Init(At("projects", "a"));
            GitRepo.Init(At("projects", "b"));
            Check.Contains(Check.Catch<CgException>(() => Repository.Init(At("projects"), author: "t")).Message, "holds other repositories", "a folder of projects");
            Check.Contains(Check.Catch<CgException>(() => Repository.Init(At("projects", "a", "src"), author: "t")).Message, "part of the git repository", "inside a git repository");
            Check.True(!Directory.Exists(Path.Combine(root, "projects", "a", "src", ".git")), "nothing was made");
            Repository.Init(At("projects", "a"), author: "t");
            Check.Contains(Check.Catch<CgException>(() => Repository.Init(At("projects", "a", "lib"), author: "t")).Message, "is a ChangeGraph repository already", "inside a cg repository");
            Repository.Init(At("projects", "b", "part"), author: "t", force: true);
            Check.Contains(Check.Catch<CgException>(() => Repository.Init(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), author: "t")).Message, "home folder", "the home folder");
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private const string LinkCs = "namespace S;\npublic interface IStore\n{\n    void Save(string name);\n}\npublic class Link\n{\n    public string Html() => \"a\";\n    public string Old() => \"o\";\n    public static int Count = 0;\n}\npublic class Memory : IStore\n{\n    public void Save(string name) { }\n}\n";
    private const string UseCs = "namespace S;\npublic class Banner\n{\n    public string Render(Link l)\n    {\n        return l.Html() + l.Old() + Link.Count;\n    }\n}\npublic class Disk : IStore\n{\n    public void Save(string name) { }\n}\n";

    /// <summary>One feature changes a file, another adds one. What the check says, and what the second recording said.</summary>
    private static (string Check, string Record, FeatureCheckReport Report) Together(string path, string before, string after, string usePath, string use, bool useFirst = false)
    {
        using var r = new TempRepo((path, before));
        r.Repo.FeatureNew("/main/Lib");
        r.Repo.FeatureNew("/main/Use");
        List<string> Do(string feature, string file, string text)
        {
            r.Repo.Switch(feature);
            r.Write(file, text);
            return r.Repo.Record(feature).Clashes;
        }
        List<string> last;
        if (useFirst) { Do("/main/Use", usePath, use); last = Do("/main/Lib", path, after); }
        else { Do("/main/Lib", path, after); last = Do("/main/Use", usePath, use); }
        var report = Checked(r.Repo);
        Check.True(report.Skipped == null, report.Skipped ?? "");
        var trial = r.Repo.TrialRelease(new[] { "/main/Lib", "/main/Use" });
        Check.Equal(string.Join("\n", report.Breaks.Select(b => $"{b}  [{b.Id}]")), string.Join("\n", trial.Warnings!), "a trial release warns of the same");
        string Short(IEnumerable<string> lines) => string.Join("; ", lines.Select(l => l.Split(" (from ")[0].Split(' ')[^1] + " " + l.Split("') ")[1].Split(": c")[0]).OrderBy(x => x, StringComparer.Ordinal));
        return (Short(report.Breaks.Select(b => b.ToString())), Short(last), report);
    }

    /// <summary>Features that fit line by line may still break each other.</summary>
    public static void FeaturesAreCheckedAgainstEachOther()
    {
        (string Check, string Record, FeatureCheckReport Report) Cs(string from, string to, bool useFirst = false, string use = UseCs)
        {
            Check.Contains(LinkCs, from, "the test's own text");
            return Together("Link.cs", LinkCs, LinkCs.Replace(from, to), "Use.cs", use, useFirst);
        }

        foreach (var useFirst in new[] { false, true })
        {
            var (check, record, report) = Cs("Html()", "Html(string campaign)", useFirst);
            Check.Equal("S.Banner.Render calls Link.Html with no arguments, but it is Html(campaign) now", check, "a new parameter");
            Check.Equal(check, record, "said when recording as well, whichever came first");
            Check.Equal("main/Use", report.Breaks[0].User, "whose code");
            Check.Equal("main/Lib", report.Breaks[0].By?.Origin, "whose change");
            Check.True(report.Breaks[0].At.StartsWith("Use.cs:6 ", StringComparison.Ordinal), "where: " + report.Breaks[0].At);

            (check, record, _) = Cs("    public string Old() => \"o\";\n    public static int Count = 0;\n", "", useFirst);
            Check.Equal("S.Banner.Render uses Link.Count, which is no longer there; S.Banner.Render uses Link.Old, which is no longer there", check, "removed");
            Check.Equal(check, record, "removed, when recording");
        }
        Check.Equal("S.Disk must have Save(name, n) for IStore, and has Save(name)", Cs("Save(string name)", "Save(string name, int n)").Check, "an interface with another parameter");
        var asks = Cs("    void Save(string name);\n", "    void Save(string name);\n    void Load();\n");
        Check.Equal("S.Disk must have Load() for IStore", asks.Check, "an interface that asks for more");
        Check.Equal(asks.Check, asks.Record, "an interface that asks for more, when recording");
        Check.Contains(Cs("    public string Html() => \"a\";\n", "    public string Html(int size) => \"a\";\n", use: "namespace S;\npublic class Banner\n{\n    public System.Func<string> Render(Link l) => l.Html;\n}\n").Check, "hands over Link.Html as a function", "not called, handed over");

        Check.Equal("", Cs("Html()", "Html(string campaign = \"\")").Check, "an optional parameter");
        Check.Equal("", Cs("Html() => \"a\";", "Html() => \"a\";\n    public string Html(int size) => \"b\";").Check, "an overload");
        Check.Equal("", Cs("Html() => \"a\"", "Html() => \"changed\"").Check, "only what it does");
        Check.Equal("", Cs("Html()", "ToHtml()").Check, "a rename, which is carried into the other feature's calls");
    }

    /// <summary>The same clash in other languages.</summary>
    public static void FeaturesAreCheckedInOtherLanguages()
    {
        void Both(string language, string path, string text, string usePath, string use, params (string From, string To)[] edits)
        {
            var after = text;
            foreach (var (from, to) in edits) { Check.Contains(after, from, language); after = after.Replace(from, to); }
            var (check, record, _) = Together(path, text, after, usePath, use);
            Check.Equal(2, check.Split(" calls ").Length - 1, language + ": " + check);
            Check.Equal(check, record, language + " when recording");
        }
        Both("Python", "lib.py", "class Link:\n    def html(self):\n        return 1\n\ndef load(a):\n    return a\n", "use.py", "from lib import Link, load\n\ndef show():\n    x = Link()\n    return x.html() + load(1)\n", ("html(self)", "html(self, c)"), ("load(a)", "load(a, b)"));
        Both("TypeScript", "lib.ts", "export class Link {\n  html(): number { return 1; }\n}\nexport function load(a: number): number { return a; }\n", "use.ts", "import { Link, load } from './lib';\nexport function show(x: Link): number {\n  return x.html() + load(1);\n}\n", ("html()", "html(c: string)"), ("load(a: number)", "load(a: number, b: number)"));
        Both("Java", "Link.java", "public class Link {\n    public int html() { return 1; }\n    public static int load(int a) { return a; }\n}\n", "Use.java", "public class Use {\n    int show(Link x) {\n        return x.html() + Link.load(1);\n    }\n}\n", ("html()", "html(String c)"), ("load(int a)", "load(int a, int b)"));
        Both("Go", "link.go", "package shop\n\ntype Link struct{}\n\nfunc (l *Link) Html() int { return 1 }\n\nfunc load(a int) int { return a }\n", "use.go", "package shop\n\nfunc show(x *Link) int {\n\treturn x.Html() + load(1)\n}\n", ("Html()", "Html(c string)"), ("load(a int)", "load(a int, b int)"));
        Both("Rust", "src/lib.rs", "mod show;\n\npub struct Link;\n\nimpl Link {\n    pub fn html(&self) -> i32 { 1 }\n}\n\npub fn load(a: i32) -> i32 { a }\n", "src/show.rs", "use crate::{Link, load};\n\npub fn show(x: &Link) -> i32 {\n    x.html() + load(1)\n}\n", ("html(&self)", "html(&self, c: i32)"), ("load(a: i32)", "load(a: i32, b: i32)"));
        Both("Swift", "Link.swift", "class Link {\n    func html() -> Int { return 1 }\n}\nfunc load(a: Int) -> Int { return a }\n", "Use.swift", "func show(x: Link) -> Int {\n    return x.html() + load(a: 1)\n}\n", ("html()", "html(c: String)"), ("load(a: Int)", "load(a: Int, b: Int)"));
        Both("Kotlin", "Link.kt", "class Link {\n    fun html(): Int { return 1 }\n}\nfun load(a: Int): Int { return a }\n", "Use.kt", "fun show(x: Link): Int {\n    return x.html() + load(1)\n}\n", ("html()", "html(c: String)"), ("load(a: Int)", "load(a: Int, b: Int)"));
    }

    /// <summary>What a feature has or lives with by itself is not a break between features.</summary>
    public static void OnlyBreaksBetweenFeaturesAreTold()
    {
        // The code is wrong already, or is right in a way the resolver does not see.
        var calls = "namespace S;\npublic class Banner\n{\n    public string Render(Link l) => l.Html(1, 2);\n}\n";
        Check.Equal("", Together("Link.cs", LinkCs, LinkCs.Replace("Old()", "Older()"), "Use.cs", calls).Check, "wrong by itself");

        // Lib removes its own Html and goes on calling it: a library has it now.
        var text = LinkCs + "public class Page\n{\n    public string All(Link l) => l.Old();\n}\n";
        using (var r = new TempRepo(("Link.cs", text)))
        {
            r.Repo.FeatureNew("/main/Lib");
            r.Repo.FeatureNew("/main/Use");
            r.Repo.Switch("/main/Lib");
            r.Write("Link.cs", text.Replace("    public string Old() => \"o\";\n", ""));
            r.Repo.Record("lib");
            r.Repo.Switch("/main/Use");
            r.Write("Other.cs", "class Other\n{\n}\n");
            r.Repo.Record("use");
            Check.Equal(0, Checked(r.Repo).Breaks.Count, "a feature that lives with it");
            Check.Throws<CgException>(() => r.Repo.FeatureCheck(new[] { "/main/Nothing" }), "an unknown feature");
        }

        // Both edit one method, in different places: no conflict, but worth a look.
        using (var r = new TempRepo(("a.cs", "class A\n{\n    int Run()\n    {\n        var a = 1;\n        var b = 2;\n        var c = 3;\n        var d = 4;\n        return a + b + c + d;\n    }\n}\n")))
        {
            foreach (var (name, from, to) in new[] { ("One", "a = 1", "a = 10"), ("Two", "d = 4", "d = 40") })
            {
                r.Repo.Switch("/main");
                r.Repo.FeatureNew("/main/" + name);
                r.Repo.Switch("/main/" + name);
                r.Write("a.cs", r.Read("a.cs").Replace(from, to));
                r.Repo.Record(name);
            }
            var report = Checked(r.Repo);
            Check.Equal("a.cs method Run: main/One main/Two", string.Join("; ", report.Shared.Select(s => s.At + ": " + string.Join(" ", s.Features))), "a method both edit");
            Check.Equal(0, report.Breaks.Count + report.Conflicts.Count, "and nothing broken");
        }
    }

    /// <summary>Whoever renames something sees the rest of the code: the same word left elsewhere means something else.</summary>
    public static void RenameLeavesWhatItsAuthorLeft()
    {
        using var r = new TempRepo(("a.cs", "using Splunk.Client;\n\nclass A\n{\n    int Splunk() => 1;\n    int Two() => Splunk();\n}\n"));
        r.Feature("F");
        r.Write("a.cs", "using Splunk.Client;\n\nclass A\n{\n    int SplunkHttp() => 1;\n    int Two() => SplunkHttp();\n}\n");
        var recorded = r.Repo.Record("rename the method, not the library");
        Check.Equal(0, recorded.Drift.Count, "what was recorded is what is on disk");
        Check.Contains(r.Repo.SnapshotOf("F").Render("a.cs"), "using Splunk.Client;", "the library keeps its name");
    }

    /// <summary>
    /// Whether a parameter takes a value, by each language's own rules: lines that end in "no" are the ones the language
    /// refuses. The C#, Java, Go, TypeScript, Rust, Scala, C++ and Python samples were checked with their compilers (or Pyright).
    /// </summary>
    public static void ParametersTakeWhatTheLanguageSays()
    {
        foreach (var (path, raw) in TypeSamples)
        {
            var text = raw.ReplaceLineEndings("\n");
            var map = MapOf((path, text));
            var lines = text.Split('\n');
            var expected = Enumerable.Range(0, lines.Length).Where(n => lines[n].EndsWith(" no", StringComparison.Ordinal)).ToList();
            var got = map.Misfits.Select(m => m.Line).Distinct().OrderBy(n => n).ToList();
            Check.Equal("", string.Join(" | ", got.Except(expected).Select(n => lines[n].Trim())), path + ": refused, and should not be");
            Check.Equal("", string.Join(" | ", expected.Except(got).Select(n => lines[n].Trim())), path + ": should be refused");
        }
    }

    private static readonly (string Path, string Text)[] TypeSamples =
    {
        ("a.cs", """
            using System;
            using System.Collections.Generic;
            namespace S;
            interface IPay { int Total(); }
            class Order : IPay { public int Total() => 1; public string Note = ""; public long Big; }
            class Gift : Order { }
            class Ticket
            {
                public static implicit operator Money(Ticket t) => new Money();
            }
            class Money { }
            class Orders : List<Order> { }
            enum Kind { A, B }
            class Shop
            {
                void Pay(Order o) { }
                void Any(object o) { }
                void Face(IPay p) { }
                void Many(IEnumerable<Order> o) { }
                void Cash(Money m) { }
                void Int(int n) { }
                void Long(long n) { }
                void Text(string s) { }
                void Of(Kind k) { }
                void Is(bool b) { }
                void Char(char c) { }
                void Two(int n) { }
                void Two(string s) { }
                void Opt(Order o, int n = 1, string s = "") { }
                void Gen<T>(T one, List<T> all) { }
                void Run(Order o, Gift g, Ticket t, IPay p, object x, List<Gift> gifts, int[] ns, int i, Orders all, dynamic d, Kind k)
                {
                    Pay(o); Pay(g); Any(t); Face(o); Face(g); Many(gifts); Cash(t); Long(i); Long(1); Int('a'); Text(o.Note + 1); Two("a"); Two(1); Many(all); Pay(d); Pay(null); Gen(1, new List<int>());
                    Is(i == 1); Is(!true); Char('x'); Any(1); Opt(g, s: "a"); Of(Kind.A); Of(0); Int(-1); Int(ns[0]); Int(ns.Length);
                    Pay(t); // no
                    Pay(p); // no
                    Pay(x); // no
                    Pay("a"); // no
                    Pay(1); // no
                    Face(t); // no
                    Many(ns); // no
                    Int("a"); // no
                    Int(1.5); // no
                    Int(o.Big); // no
                    Int(o); // no
                    Text(1); // no
                    Text(o); // no
                    Text('a'); // no
                    Is(1); // no
                    Two(o); // no
                    Int(ns); // no
                    Opt(o, s: 1); // no
                    Opt(o, "a"); // no

                    Of(o); // no
                    Pay(new Ticket()); // no
                    Text(o.Total()); // no
                    Many(gifts[0]); // no
                }
            }
            """),
        ("A.java", """
            import java.util.*;
            interface IPay { int total(); }
            class Order implements IPay { public int total() { return 1; } String note = ""; long big; }
            class Gift extends Order { }
            class Ticket { }
            class A {
                void pay(Order o) { }
                void any(Object o) { }
                void face(IPay p) { }
                void many(Collection<? extends Order> o) { }
                void in(int n) { }
                void lon(long n) { }
                void text(String s) { }
                void is(boolean b) { }
                void two(int n) { }
                void two(String s) { }
                <T> void gen(T a, List<T> b) { }
                void date(Date d) { }
                void run(Order o, Gift g, Ticket t, IPay p, Object x, List<Gift> gifts, int[] ns, Integer box, Date day) {
                    pay(o); pay(g); any(t); face(o); many(gifts); lon(1); lon(box); in(box); in('a'); text(o.note + 1); two("a"); two(1); pay(null); any(1); gen(1, new ArrayList<Integer>()); date(day); is(o == g); in(ns[0]); in(ns.length);
                    pay(t); // no
                    pay(p); // no
                    pay(x); // no
                    pay("a"); // no
                    face(t); // no
                    in("a"); // no
                    in(1.5); // no
                    in(o.big); // no
                    text(1); // no
                    text(o); // no
                    is(1); // no
                    two(o); // no
                    many(ns); // no
                    date(o); // no
                    pay(day); // no
                    text(day); // no
                    in(ns); // no
                    text(o.total()); // no
                }
            }
            """),
        ("a.go", """
            package main

            import "time"

            type Payer interface{ Total() int }
            type Named interface {
            	Payer
            	Name() string
            }
            type Order struct{ note string }

            func (o *Order) Total() int { return 1 }

            type Gift struct {
            	*Order
            	big int64
            }

            func (g *Gift) Name() string { return "" }

            type Ticket struct{}
            type Id string

            func pay(o *Order)     {}
            func face(p Payer)     {}
            func name(n Named)     {}
            func in(n int)         {}
            func fl(n float64)     {}
            func text(s string)    {}
            func id(i Id)          {}
            func anyOf(x any)      {}
            func many(o []*Order)  {}
            func wait(d time.Duration) {}
            func main() {
            	o, g, t := &Order{}, &Gift{}, &Ticket{}
            	var i int
            	var p Payer = o
            	var all []*Order
            	pay(o); face(o); face(g); name(g); in(1); fl(1); in('a'); text("a"); id("a"); anyOf(t); many(all); many(all[1:]); wait(1); face(p); pay(all[0]); text(o.note + "a"); in(i + 1)
            	pay(t) // no
            	pay(g) // no
            	face(t) // no
            	name(o) // no
            	in("a") // no
            	fl(i) // no
            	text(i) // no
            	text(o) // no
            	in(g.big) // no
            	pay(p) // no
            	many(o) // no
            	text(o.Total()) // no
            	pay(all) // no
            }
            """),
        ("a.ts", """
            interface Payer { total(): number; note?: string }
            class Order implements Payer { total(): number { return 1 } id: string = '' }
            class Gift extends Order { to: string = '' }
            class Ticket { seat: number = 1 }
            class Money { total(): number { return 1 } id: string = '' }
            type Id = string | number
            function pay(o: Order): void {}
            function face(p: Payer): void {}
            function num(n: number): void {}
            function text(s: string): void {}
            function id(i: Id): void {}
            function many(o: Order[]): void {}
            function each(o: ReadonlyArray<Order>): void {}
            function any1(x: unknown): void {}
            function opt(o: Order | null, n?: number): void {}
            function gen<T>(a: T, b: T[]): void {}
            export function run(o: Order, g: Gift, t: Ticket, m: Money, all: Gift[], x: any, u: string | undefined): void {
              pay(o); pay(g); pay(m); face(o); face(m); face(t as any); num(1); text(o.id + 1); id(1); id('a'); many(all); each(all); any1(t); opt(null); opt(o, 2); pay(x); gen(1, [2])
              if (typeof u === 'string') text(u)
              pay(t) // no
              face(t) // no
              num('a') // no
              text(1) // no
              text(o) // no
              num(o.id) // no
              pay('a') // no
              many(o) // no
              num(all) // no
              text(o.total()) // no
            }
            """),
        ("a.rs", """
            trait Payer { fn total(&self) -> i32; }
            struct Order { note: String, big: i64 }
            impl Payer for Order { fn total(&self) -> i32 { 1 } }
            impl Payer for i32 { fn total(&self) -> i32 { 1 } }
            struct Ticket { seat: i32 }
            fn pay(_o: &Order) {}
            fn face(_p: &dyn Payer) {}
            fn int(_n: i32) {}
            fn text(_s: &str) {}
            fn own(_s: String) {}
            fn is(_b: bool) {}
            fn real(_f: f64) {}
            fn main() {
                let o = Order { note: String::new(), big: 1 };
                let t = Ticket { seat: 1 };
                let s = "a";
                pay(&o); face(&o); face(&1); int(1); text("a"); text(&o.note); own(o.note.clone()); is(o.big == 1); real(1.5); text(s);
                pay(&t); // no
                face(&t); // no
                int("a"); // no
                int(o.big); // no
                text(1); // no
                own(s); // no
                is(1); // no
                int(1.5); // no
                text(&t); // no
                text(o.total()); // no
            }
            """),
        ("a.scala", """
            trait Payer { def total: Int }
            class Order extends Payer { def total: Int = 1; val note: String = "" }
            class Gift extends Order
            class Ticket
            object Main {
              def pay(o: Order): Unit = {}
              def face(p: Payer): Unit = {}
              def int(n: Int): Unit = {}
              def long(n: Long): Unit = {}
              def text(s: String): Unit = {}
              def any(x: Any): Unit = {}
              def run(o: Order, g: Gift, t: Ticket, p: Payer, i: Int): Unit = {
                pay(o); pay(g); face(o); int(1); long(1); long(i); text("a"); any(t); any(1); text(o.note)
                int("a") // no
                text(1) // no
                text(i) // no
              }
            }
            """),
        ("a.py", """
            from __future__ import annotations
            import typing as t


            class Payer:
                def total(self) -> int:
                    return 1


            class Order(Payer):
                note: str = ""


            class Gift(Order):
                pass


            class Ticket:
                pass


            def pay(o: Order) -> None: ...
            def face(p: Payer) -> None: ...
            def num(n: int) -> None: ...
            def real(f: float) -> None: ...
            def text(s: str) -> None: ...
            def many(o: t.Sequence[Order]) -> None: ...
            def anyone(x: object) -> None: ...
            def maybe(o: Order | None, n: t.Optional[int] = None) -> None: ...
            def run(o: Order, g: Gift, k: Ticket, all: list[Order], p: Payer) -> None:
                pay(o); pay(g); face(o); num(1); num(True); real(1); text("a"); many(all); anyone(k); maybe(None); maybe(o, 2); text(o.note)
                pay(k)  # no
                face(k)  # no
                num("a")  # no
                text(1)  # no
                pay("a")  # no
                num(o)  # no
                text(o.total())  # no
                text(all)  # no
                maybe(k)  # no
            """),
        ("a.kt", """
            interface Payer { fun total(): Int }
            open class Order : Payer { override fun total(): Int { return 1 }
                val note: String = "" }
            class Gift : Order()
            class Ticket
            fun pay(o: Order) {}
            fun face(p: Payer) {}
            fun int(n: Int) {}
            fun long(n: Long) {}
            fun text(s: String) {}
            fun any(x: Any?) {}
            fun many(o: List<Order>) {}
            fun run(o: Order, g: Gift, t: Ticket, p: Payer, i: Int, all: MutableList<Gift>) {
                pay(o); pay(g); face(o); int(1); long(1); text("a" + i); any(t); many(all); text(o.note)
                if (p is Order) pay(p)
                pay(t) // no
                face(t) // no
                int("a") // no
                long(i) // no
                text(1) // no
                text(o) // no
                many(o) // no
                text(o.total()) // no
            }
            """),
        ("a.swift", """
            protocol Payer { func total() -> Int }
            class Order: Payer { func total() -> Int { return 1 }
                var note: String = "" }
            class Gift: Order {}
            class Ticket {}
            extension Int: Payer { func total() -> Int { return 1 } }
            func pay(_ o: Order) {}
            func face(_ p: Payer) {}
            func int(n: Int) {}
            func real(_ f: Double) {}
            func text(_ s: String) {}
            func any(_ x: Any) {}
            func run(o: Order, g: Gift, t: Ticket, i: Int) {
                pay(o); pay(g); face(o); face(1); int(n: 1); real(1); text("a"); any(t); text(o.note)
                pay(t) // no
                int(n: "a") // no
                real(i) // no
                text(1) // no
                text(o) // no
                text(o.total()) // no
            }
            """),
        ("a.dart", """
            abstract class Payer { int total(); }
            class Order implements Payer { int total() { return 1; } String note = ''; }
            class Gift extends Order {}
            class Ticket {}
            void pay(Order o) {}
            void face(Payer p) {}
            void whole(int n) {}
            void real(double d) {}
            void text(String s) {}
            void any(Object? x) {}
            void many(Iterable<Order> o) {}
            void run(Order o, Gift g, Ticket t, int i, List<Gift> all, dynamic d) {
              pay(o); pay(g); face(o); whole(1); real(1); text('a'); any(t); many(all); pay(d); text(o.note);
              pay(t); // no
              face(t); // no
              whole('a'); // no
              real(i); // no
              text(1); // no
              text(o); // no
              whole(all); // no
              text(o.total()); // no
            }
            """),
        ("a.php", """
            <?php
            interface Payer { public function total(): int; }
            class Order implements Payer { public function total(): int { return 1; } }
            class Gift extends Order {}
            class Ticket {}
            class Shop {
                public function pay(Order $o): void {}
                public function face(Payer $p): void {}
                public function whole(int $n): void {}
                public function many(array $a): void {}
                public function maybe(?Order $o, int|string $x = 1): void {}
                public function run(Order $o, Gift $g, Ticket $t): void {
                    $this->pay($o); $this->pay($g); $this->face($o); $this->whole(1); $this->many([1]); $this->maybe(null); $this->maybe($o, 'a');
                    $this->pay($t); // no
                    $this->face($t); // no
                    $this->pay('a'); // no
                    $this->whole($o); // no
                    $this->many($o); // no
                    $this->many(1); // no
                    $this->maybe($t); // no
                }
            }
            """),
        ("a.cpp", """
            struct Order { int total; };
            struct Gift : Order { };
            struct Ticket { int seat; };
            struct Money { Money(int n) : cents(n) {} int cents; };
            void pay(Order& o) {}
            void cash(Money m) {}
            void ptr(Order* o) {}
            void run(Order& o, Gift& g, Ticket& t, Gift* gp) {
                pay(o); pay(g); cash(1); cash(o.total); ptr(gp); ptr(&g);
                pay(t); // no
                ptr(&t); // no
            }
            """),
    };

    /// <summary>Between features: the parameter changed, the argument did, or one is no longer a base of the other.</summary>
    public static void FeaturesAreCheckedByType()
    {
        const string lib = "namespace S;\npublic interface IShape\n{\n    double Area();\n}\npublic class Shape : IShape\n{\n    public double Area() => 1;\n}\npublic class Square : Shape\n{\n}\npublic class Page\n{\n    public int Id;\n}\n"
            + "public class Store\n{\n    public void Draw(Shape s) { }\n    public void Any(object o) { }\n    public void Look(IShape s) { }\n    public void Count(int n) { }\n    public Shape Make() => new Shape();\n}\npublic interface ISave\n{\n    void Save(string name);\n}\n";
        const string use = "namespace S;\npublic class U : ISave\n{\n    public void Save(string name) { }\n    public void R(Store st, Square sq, Page p)\n    {\n        st.Draw(sq);\n        st.Any(p);\n        st.Look(sq);\n        st.Count(3);\n        st.Count(p.Id);\n        st.Draw(st.Make());\n    }\n}\n";
        string After(string from, string to)
        {
            Check.Contains(lib, from, "the test's own text");
            var (check, record, _) = Together("Lib.cs", lib, lib.Replace(from, to), "Use.cs", use);
            Check.Equal(check, record, "the same when recording");
            return check.Replace("S.U.R ", "");
        }

        Check.Equal("", After("Draw(Shape s)", "Draw(IShape s)"), "an interface it carries out");
        Check.Equal("", After("Draw(Shape s)", "Draw(object s)"), "object takes anything");
        Check.Equal("", After("Count(int n)", "Count(long n)"), "an int is a long as well");
        Check.Equal("", After("public void Count(int n) { }", "public void Count(string n) { }\n    public void Count(int n) { }"), "another overload");
        Check.Equal("passes Page for o of Store.Any, which takes Shape now", After("Any(object o)", "Any(Shape o)"), "not object any more");
        Check.Equal("passes Shape for s of Store.Draw, which takes Square now", After("Draw(Shape s)", "Draw(Square s)"), "a base is not enough");
        Check.Equal("passes a number for n of Store.Count, which takes string now; passes int for n of Store.Count, which takes string now", After("Count(int n)", "Count(string n)"), "a string");
        Check.Equal("passes Page now for s of Store.Draw, which takes Shape", After("public Shape Make() => new Shape()", "public Page Make() => new Page()"), "the argument changed");
        Check.Equal("passes string now for n of Store.Count, which takes int", After("public int Id", "public string Id"), "a field changed");
        Check.Equal("passes Square for s of Store.Draw, which takes Shape: Square no longer is one; passes Square for s of Store.Look, which takes IShape: Square no longer is one", After("class Square : Shape", "class Square"), "it lost its base");
        Check.Equal("S.U must have Save(int name) for ISave, and has Save(string name)", After("Save(string name)", "Save(int name)"), "an interface with another type");
    }

    // ---- one command at a time, and none that leaves half its work ---------------------------------

    private static string TwoUnits(int n) => $"public class C{n}\n{{\n    public int M() => {n};\n}}\n";

    /// <summary>Enough files for a snapshot to be kept on the disk.</summary>
    private static IEnumerable<(string Path, string Text)> Many() => Enumerable.Range(100, 80).Select(n => ($"many/M{n}.cs", TwoUnits(n)));

    /// <summary>What is in order has no problems, and a cache that agrees with what the changes give.</summary>
    private static VerifyReport InOrder(TempRepo r, string when)
    {
        var v = Repository.Verify(r.Dir);
        Check.Equal("", string.Join(" | ", v.Problems), "problems " + when);
        return v;
    }

    public static void CommandsAtTheSameMomentDoNotOverwriteEachOther()
    {
        using var r = new TempRepo(Enumerable.Range(0, 6).Select(n => ($"C{n}.cs", TwoUnits(n))).ToArray());
        Parallel.For(0, 6, new ParallelOptions { MaxDegreeOfParallelism = 6 }, n =>
        {
            Repository.Open(r.Dir).FeatureNew($"/f{n}");
            File.AppendAllText(Path.Combine(r.Dir, $"C{n}.cs"), $"public class Added{n} {{ }}\n");
            Repository.Open(r.Dir).Record($"add {n}");
        });
        Repository.Open(r.Dir).Record("the rest");
        var repo = Repository.Open(r.Dir);
        Check.Equal(7, repo.Store.AllFeatures().Count(), "every feature is there");
        Check.Equal(0, repo.Status().Pending.Count, "every edit was recorded");
        var symbols = repo.SnapshotOf("main").Units.Values.Select(u => u.Name).ToHashSet();
        Check.True(Enumerable.Range(0, 6).All(n => symbols.Contains($"Added{n}")), "and is in the feature");
        var v = InOrder(r, "after commands at the same moment");
        Check.Equal("", string.Join(" | ", v.Remarks), "nothing dropped out");
    }

    public static void ACommandWaitsForTheOneThatRuns()
    {
        using var r = new TempRepo(("C1.cs", TwoUnits(1)));
        var before = Environment.GetEnvironmentVariable("CG_LOCK_WAIT");
        try
        {
            Environment.SetEnvironmentVariable("CG_LOCK_WAIT", "0.2");
            using (r.Repo.Store.Lock("record"))
            {
                var e = Check.Catch<CgException>(() => Repository.Open(r.Dir).FeatureNew("/x"));
                Check.Contains(e.Message, "'record' (process", "says who has it");
                Check.Equal(0, Repository.Open(r.Dir).Status().Pending.Count, "looking needs no lock");
            }
            Repository.Open(r.Dir).FeatureNew("/x");
        }
        finally { Environment.SetEnvironmentVariable("CG_LOCK_WAIT", before); }
    }

    public static void ACommandThatIsCutOffIsTakenBack()
    {
        using var r = new TempRepo(("C1.cs", TwoUnits(1)));
        var store = r.Repo.Store;
        // As a command would leave it that dies between two of its writes.
        store.Begin("feature land", store.CaptureRefs());
        store.SaveFeature(new Feature { Name = "half", BaseRelease = "r0" });
        store.SetHead("half");
        r.Edit("C1.cs", "=> 1", "=> 10");

        var next = Repository.Open(r.Dir);
        Check.Equal("main", next.Head, "the current feature is what it was");
        Check.True(!next.Store.HasFeature("half"), "the half-made feature is gone");
        Check.Contains(string.Join(" ", next.Notes), "'feature land'", "it says so");
        Check.Equal(1, next.Status().Pending.Count, "edits are not touched");

        // One that fails takes back what it did as well.
        Check.Throws<CgException>(() => next.Rebase("main", "r9"), "no such release");
        Check.Equal("r0", next.Store.GetFeature("main").BaseRelease!, "still on r0");
        InOrder(r, "after a command that was cut off");
    }

    public static void FilesThatWereBeingWrittenAreFinished()
    {
        using var r = new TempRepo(("A.cs", TwoUnits(1)), ("B.cs", TwoUnits(2)), ("C.cs", TwoUnits(3)));
        r.Feature("x");
        foreach (var f in new[] { "A.cs", "B.cs", "C.cs" }) r.Write(f, r.Read(f) + "public class More { }\n");
        r.Record("more");
        var x = new[] { "A.cs", "B.cs", "C.cs" }.ToDictionary(f => f, r.Read);
        r.Repo.Switch("/main");
        var main = x.Keys.ToDictionary(f => f, r.Read);
        r.Repo.Switch("/x");
        // On the way back to /main: one file is written, one is not, and one was saved by its author meanwhile.
        r.Repo.Store.UnfinishedWorkdir = new WorkdirState { Feature = "main", Commit = r.Repo.Store.GetFeature("x").Tip };
        r.Repo.Store.SetHead("main");
        r.Write("A.cs", main["A.cs"]);
        r.Write("C.cs", "// mine\n");

        var next = Repository.Open(r.Dir);
        Check.Equal(main["B.cs"], r.Read("B.cs"), "the rest was written");
        Check.Equal("// mine\n", r.Read("C.cs"), "what someone saved stays");
        Check.Contains(string.Join(" ", next.Notes), "C.cs was edited", "it says so");
        Check.Equal("C.cs", string.Join(" ", next.DirtyFiles()), "and it is an edit like any other");
    }

    public static void ChangesCannotWriteOutsideTheProject()
    {
        foreach (var path in new[] { "../evil.txt", ".git/hooks/pre-commit", "a/.git/config", "a/../../evil.txt", ".GIT/config" })
        {
            using var r = new TempRepo(("C1.cs", TwoUnits(1)));
            var c = new Change { Id = "cevil", Group = "g", Origin = "main", Time = DateTimeOffset.UtcNow, Ops = { new Op { Kind = OpKind.FileAdd, Unit = "uevil", Path = path }, new Op { Kind = OpKind.Edit, Unit = "uevil", After = r.Repo.Store.Objects.Put("x\n") } } };
            r.Repo.Store.SaveChange(c);
            var f = r.Repo.Store.GetFeature("main");
            f.Changes.Add(c.Id);
            r.Repo.Store.SaveFeature(f);
            Check.Contains(Check.Catch<CgException>(() => r.Repo.Discard()).Message, "not a place", path);
            Check.True(!File.Exists(Path.Combine(r.Dir, "..", "evil.txt")), "nothing was written");
        }
    }

    // ---- verify ---------------------------------------------------------------------------------------

    public static void VerifyFindsAndRepairsDamage()
    {
        using var r = new TempRepo(Many().Append(("C1.cs", TwoUnits(1))).Append(("notes.txt", "hello\n")).ToArray());
        r.Edit("C1.cs", "=> 1", "=> 10");
        r.Record("ten");
        r.Feature("main/x");
        r.Edit("C1.cs", "=> 10", "=> 100");
        r.Record("hundred");
        InOrder(r, "at first");
        r.Repo.Store.Close();
        var cg = Path.Combine(r.Dir, ".git", "cg");

        void Damaged(string what, Action damage)
        {
            damage();
            Check.True(Repository.Verify(r.Dir).Problems.Count > 0, what + " is noticed");
            var v = Repository.Verify(r.Dir, repair: true);
            Check.Equal("", string.Join(" | ", v.Problems), what + ": problems left");
            Check.True(v.Repaired.Count > 0, what + ": says what it did");
            var repo = Repository.Open(r.Dir);
            Check.Equal("main/x", repo.Head, what + ": the current feature");
            Check.Equal(0, repo.DirtyFiles().Count, what + ": the files are as recorded");
            repo.Store.Close();
        }
        Damaged("a feature that is not JSON", () => File.WriteAllText(Path.Combine(cg, "refs", "features", "main.json"), "{ \"name\": "));
        Damaged("a missing feature", () => File.Delete(Path.Combine(cg, "refs", "features", "main.json")));
        Damaged("a missing current feature", () => File.Delete(Path.Combine(cg, "refs", "head")));
        Damaged("a log without an end", () => File.Delete(Path.Combine(cg, "oplog", "HEAD")));
        Damaged("a damaged pack", () =>
        {
            var pack = Directory.GetFiles(Path.Combine(cg, "packs")).MaxBy(f => new FileInfo(f).Length)!;
            var bytes = File.ReadAllBytes(pack);
            for (var i = 20; i < bytes.Length / 3; i += 40) bytes[i] ^= 0x55;
            File.WriteAllBytes(pack, bytes);
        });
        Damaged("a pack that is cut off", () =>
        {
            var pack = Directory.GetFiles(Path.Combine(cg, "packs")).MaxBy(f => new FileInfo(f).Length)!;
            File.WriteAllBytes(pack, File.ReadAllBytes(pack)[..^30]);
        });
        Damaged("no packs at all", () => { foreach (var f in Directory.GetFiles(Path.Combine(cg, "packs"))) File.Delete(f); });

        // A wrong cache is no reason to give wrong files: it is not used.
        foreach (var f in Directory.GetFiles(Path.Combine(cg, "cache"), "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(f);
            bytes[bytes.Length / 2] ^= 0x55;
            File.WriteAllBytes(f, bytes);
        }
        InOrder(r, "with a damaged cache");
    }

    public static void VerifySaysWhatIsLost()
    {
        using var r = new TempRepo(("C1.cs", TwoUnits(1)));
        r.Edit("C1.cs", "=> 1", "=> 10");
        r.Record("ten");
        r.Repo.Store.Close();
        // Without git's commits there is nothing to read the changes from again.
        foreach (var f in Directory.GetFiles(Path.Combine(r.Dir, ".git", "cg", "packs"))) File.Delete(f);
        var v = Repository.Verify(r.Dir);
        Check.True(v.Problems.Any(p => p.Contains("needed by") && p.Contains("/main")), "says what it affects: " + string.Join(" | ", v.Problems));
        Check.Contains(r.Read("C1.cs"), "=> 10", "the files at hand are not touched");
        r.Edit("C1.cs", "=> 10", "=> 11");
        Check.Contains(Check.Catch<CgException>(() => Repository.Open(r.Dir).Status()).Message, "cg verify", "other commands point there");
        var again = Repository.Verify(r.Dir, repair: true);
        Check.True(!again.Problems.Any(p => p.Contains("change ")), "every change is read again: " + string.Join(" | ", again.Problems));
        Check.Equal(1, Repository.Open(r.Dir).Status().Pending.Count, "and work goes on");
    }

    // ---- what is kept to save time --------------------------------------------------------------------

    public static void KeptSnapshotsAreWhatTheChangesGive()
    {
        using var r = new TempRepo(Many().Append(("Calc.cs", CalcCs)).Append(("Use.cs", "public class Use\n{\n    public int Two(Calculator c) => c.Add(1, 1);\n}\n")).ToArray());
        Check.True(Directory.GetFiles(Path.Combine(r.Dir, ".git", "cg", "cache"), "*", SearchOption.AllDirectories).Any(f => f.Contains("snapshots")), "one is kept on the disk");
        var random = new Random(7);
        r.Feature("a", false);
        r.Feature("b", false);
        r.Feature("a/s", false);
        var features = new[] { "main", "a", "b", "a/s" };
        for (var i = 0; i < 24; i++)
        {
            r.Repo.Switch("/" + features[random.Next(4)]);
            var use = r.Read("Use.cs");
            if (i % 4 == 0) foreach (var f in new[] { "Calc.cs", "Use.cs" }) r.Write(f, System.Text.RegularExpressions.Regex.Replace(r.Read(f), @"\b(Add|Plus\d+)\b", "Plus" + i));
            else r.Write("Use.cs", use.TrimEnd()[..^1] + $"    public int U{i}(Calculator c) => c.{System.Text.RegularExpressions.Regex.Match(use, @"c\.(\w+)").Groups[1].Value}({i}, 1);\n}}\n");
            Check.Equal("", string.Join(" ", r.Record("step " + i).Drift), $"step {i} is recorded as it is on disk");
        }
        InOrder(r, "after renames and calls in four features");
    }

    public static void FilesAreReadAgainWhenTheyMayHaveChanged()
    {
        using var r = new TempRepo(("a.txt", "one\n"), ("b.txt", "two\n"));
        var old = DateTime.UtcNow.AddHours(-1);
        foreach (var f in new[] { "a.txt", "b.txt" }) File.SetLastWriteTimeUtc(Path.Combine(r.Dir, f), old);
        Check.Equal(0, r.Repo.DirtyFiles().Count, "clean");
        r.Write("a.txt", "eno\n"); // as long as before
        Check.Equal("a.txt", string.Join(" ", r.Repo.DirtyFiles()), "a new time is enough");
        r.Write("a.txt", "neo\n");
        r.Repo.Record("neo", "test");
        r.Write("a.txt", "oen\n");
        Check.Equal("a.txt", string.Join(" ", r.Repo.DirtyFiles()), "also right after a recording");

        // Not UTF-8, or no text at all: versioned as a whole.
        r.WriteBytes("latin.txt", new byte[] { 0x63, 0x61, 0x66, 0xE9, 0x0A });
        r.Repo.Record("again", "test");
        r.Feature("x");
        r.WriteBytes("latin.txt", new byte[] { 0x63, 0xE9, 0x0A });
        r.Repo.Record("shorter", "test");
        r.Repo.Switch("/main");
        Check.Equal(0xE9, (int)File.ReadAllBytes(Path.Combine(r.Dir, "latin.txt"))[3], "it stays as it is");
    }

    private static readonly (string Path, string Text)[] Site =
    {
        ("index.html", "<html>\n<head>\n<link rel=\"stylesheet\" href=\"site.css\">\n<script src=\"app.js\"></script>\n</head>\n<body>\n<p id=\"menu\">x</p>\n</body>\n</html>\n"),
        ("site.css", "body {\n  margin: 0;\n}\n\n.card {\n  color: red;\n}\n\n.card:hover {\n  color: blue;\n}\n\n.wide {\n  width: 9em;\n}\n"),
        ("app.js", "function save(x) {\n  return x;\n}\n"),
        ("Views/Orders/Index.cshtml", "@model Shop.Order\n<b>@Model.Total</b>\n"),
        ("Views/Shared/_Line.cshtml", "<i>line</i>\n"),
        ("Order.cs", "namespace Shop;\npublic class Order\n{\n    public int Total { get; set; }\n    public string Name { get; set; } = \"\";\n}\npublic class Other\n{\n    public string Name { get; set; } = \"\";\n}\n"),
        ("OrdersController.cs", "namespace Shop;\npublic class OrdersController : Controller\n{\n    public object Index()\n    {\n        return View(new Order());\n    }\n    public object Pay()\n    {\n        return View(\"Index\");\n    }\n}\n"),
        ("Card.razor", "<b class=\"card\">@Amount</b>\n\n@code {\n    [Parameter] public int Amount { get; set; }\n\n    [Parameter] public string Name { get; set; } = \"\";\n}\n"),
    };

    /// <summary>What checking all features at once says when one feature changes the library and another one uses it.</summary>
    private static string BreaksBetween((string Path, string Text)[] start, (string Path, string? Text)[] lib, params (string Path, string Text)[] use)
    {
        using var r = new TempRepo(start);
        r.Repo.FeatureNew("/main/Lib");
        r.Repo.FeatureNew("/main/Use");
        r.Repo.Switch("/main/Lib");
        foreach (var (path, text) in lib) if (text == null) File.Delete(Path.Combine(r.Dir, path)); else r.Write(path, text);
        r.Repo.Record("lib");
        r.Repo.Switch("/main/Use");
        foreach (var (path, text) in use) r.Write(path, text);
        r.Repo.Record("use");
        var report = Checked(r.Repo);
        Check.True(report.Skipped == null, report.Skipped ?? "");
        return string.Join("; ", report.Breaks.Select(b => b.At.Split(' ')[0] + " " + b.Problem));
    }

    private static readonly (string Path, string Text)[] NextShop =
    {
        ("package.json", "{ \"name\": \"shop\", \"dependencies\": { \"next\": \"16.0.0\" } }\n"),
        ("tsconfig.json", "{ \"compilerOptions\": { \"paths\": { \"@/*\": [\"./*\"] } } }\n"),
        ("components/card.tsx", "type CardProps = { total: number; note?: string }\n\nexport function Card({ total, note }: CardProps) {\n  return <b title={note}>{total}</b>\n}\n"),
        ("components/other.tsx", "export function Other({ total }: { total: number }) {\n  return <i>{total}</i>\n}\n"),
        ("app/layout.tsx", "export default function Layout({ children }) {\n  return <main>{children}</main>\n}\n"),
        ("app/page.tsx", "export default function Home() {\n  return <h1>Shop</h1>\n}\n"),
        ("app/orders/page.tsx", "export default function Orders() {\n  return <h1>Orders</h1>\n}\n"),
    };

    /// <summary>React components and their props, Next.js pages and their addresses, in different features.</summary>
    public static void ComponentsAreCheckedAgainstWhatTheyAreGiven()
    {
        (string, string?)[] Edit(string path, string from, string to)
        {
            var was = NextShop.First(s => s.Path == path).Text;
            Check.Contains(was, from, "the test's own text");
            return new[] { (path, (string?)was.Replace(from, to)) };
        }
        (string, string)[] New(string body) => new[] { ("app/new/page.tsx", "import { Card } from '@/components/card'\n\nexport default function New(props) {\n  return <p>" + body + "</p>\n}\n") };
        const string card = "components/card.tsx", at = "app/new/page.tsx:4 ";

        Check.Equal(at + "does not give Card its sign, which it asks for now", BreaksBetween(NextShop, Edit(card, "note?: string", "note?: string; sign: string"), New("<Card total={1} />")), "a prop that is needed now");
        Check.Equal("", BreaksBetween(NextShop, Edit(card, "note?: string", "note?: string; sign?: string"), New("<Card total={1} />")), "a prop that may be left out");
        Check.Equal("", BreaksBetween(NextShop, Edit(card, "note?: string", "note?: string; sign: string"), New("<Card {...props} />")), "props passed on whole");
        Check.Equal(at + "uses CardProps.note, which is no longer there", BreaksBetween(NextShop, Edit(card, "note?: string", "wide?: boolean; big?: boolean").Select(x => (x.Item1, x.Item2!.Replace("total, note", "total").Replace(" title={note}", ""))).ToArray()!, New("<Card total={1} note=\"x\" />")), "a prop that is gone");
        Check.Equal(at + "uses page.tsx, which is no longer there", BreaksBetween(NextShop, new[] { ("app/orders/page.tsx", (string?)null) }, New("<a href=\"/orders\">Orders</a>")), "a link to a page that is gone");
        Check.Equal("", BreaksBetween(NextShop, new[] { ("app/orders/page.tsx", (string?)null) }, New("<a href=\"/about\">About</a>")), "a link to a page that never was");
        Check.Equal("", BreaksBetween(NextShop, Edit("components/other.tsx", "total: number", "total: number; sign: string"), New("<Card total={1} />")), "another component");
        // What an alias in tsconfig.json leads to is a file like any other.
        Check.Contains(BreaksBetween(NextShop, new[] { (card, (string?)null) }, New("<Card total={1} />")), "uses Card, which is no longer there", "a component that is gone");
    }

    private static readonly (string Path, string Text)[] VueShop =
    {
        ("src/OrderCard.vue", "<script setup lang=\"ts\">\ndefineProps<{ total: number; note?: string }>()\ndefineEmits<{ pay: [] }>()\n</script>\n\n<template>\n  <b class=\"card\" @click=\"$emit('pay')\">{{ total }} {{ note }}</b>\n</template>\n"),
        ("src/OldCard.vue", "<template>\n  <b>{{ total }}</b>\n</template>\n\n<script>\nexport default {\n  props: { total: { type: Number, required: true }, note: String },\n  emits: ['pay'],\n}\n</script>\n"),
        ("src/useCart.ts", "import { ref } from 'vue'\n\nexport function useCart() {\n  const items = ref([])\n  const clear = () => { items.value = [] }\n  return { items, clear }\n}\n"),
        ("src/App.vue", "<template>\n  <p>Shop</p>\n</template>\n"),
    };

    /// <summary>Components of Vue, what they take and give, and the code their templates use, in different features.</summary>
    public static void VueComponentsAreCheckedAgainstEachOther()
    {
        (string, string?)[] Edit(string path, string from, string to)
        {
            var was = VueShop.First(s => s.Path == path).Text;
            Check.Contains(was, from, "the test's own text");
            return new[] { (path, (string?)was.Replace(from, to)) };
        }
        (string, string) New(string body) => ("src/New.vue", "<script setup lang=\"ts\">\nimport OrderCard from './OrderCard.vue'\nimport OldCard from './OldCard.vue'\nimport { useCart } from './useCart'\nconst cart = useCart()\nconst { clear } = useCart()\n</script>\n\n<template>\n  <main>" + body + "</main>\n</template>\n");
        const string card = "src/OrderCard.vue", old = "src/OldCard.vue", at = "src/New.vue:10 ";

        Check.Equal(at + "does not give OrderCard its sign, which it asks for now", BreaksBetween(VueShop, Edit(card, "note?: string", "note?: string; sign: string"), New("<order-card :total=\"1\" />")), "a prop that is needed now");
        Check.Equal(at + "does not give OldCard its note, which it asks for now", BreaksBetween(VueShop, Edit(old, "note: String", "note: { type: String, required: true }"), New("<OldCard :total=\"1\" />")), "a prop that is needed now, declared at run time");
        Check.Equal("", BreaksBetween(VueShop, Edit(card, "note?: string", "note?: string; sign?: string"), New("<OrderCard :total=\"1\" />")), "a prop that may be left out");
        Check.Contains(BreaksBetween(VueShop, new[] { (card, (string?)VueShop[0].Text.Replace("; note?: string", "; wide?: boolean; big?: boolean").Replace(" {{ note }}", "")) }, New("<OrderCard :total=\"1\" note=\"x\" />")), "note, which is no longer there", "a prop that is gone");
        Check.Contains(BreaksBetween(VueShop, Edit(card, "pay: []", "close: []; open: []"), New("<OrderCard :total=\"1\" @pay=\"clear\" />")), "pay, which is no longer there", "an event that is gone");
        Check.Contains(BreaksBetween(VueShop, new[] { (card, (string?)null) }, New("<OrderCard :total=\"1\" />")), "uses OrderCard, which is no longer there", "a component that is gone");
        Check.Contains(BreaksBetween(VueShop, Edit("src/useCart.ts", "return { items, clear }", "return { items }"), New("<b @click=\"cart.clear()\">x</b>")), "clear, which is no longer there", "what a function gives back");
        Check.Equal("", BreaksBetween(VueShop, Edit("src/App.vue", "Shop", "Store"), New("<OrderCard :total=\"1\" @pay=\"clear\" />")), "nothing that matters");
    }

    private static readonly (string Path, string Text)[] AngularShop =
    {
        ("src/order.ts", "export interface Order {\n  total: number\n  note: string\n}\n"),
        ("src/card.component.ts", "import { Component, EventEmitter, Input, Output } from '@angular/core'\nimport { Order } from './order'\n\n@Component({ selector: 'app-card', templateUrl: './card.component.html' })\nexport class CardComponent {\n  @Input({ required: true }) order!: Order\n\n  @Input() size = 1\n\n  @Output() picked = new EventEmitter<Order>()\n\n  pick() {\n    this.picked.emit(this.order)\n  }\n}\n"),
        ("src/card.component.html", "<b (click)=\"pick()\">{{ order.total }}</b>\n"),
        ("src/list.component.ts", "import { Component } from '@angular/core'\n\n@Component({ selector: 'app-list', templateUrl: './list.component.html' })\nexport class ListComponent {\n  orders = []\n\n  title = 'Orders'\n\n  add(order) {\n    this.orders.push(order)\n  }\n}\n"),
        ("src/list.component.html", "<h1>List</h1>\n"),
    };

    /// <summary>Angular: templates and the classes they belong to, in different features.</summary>
    public static void AngularTemplatesAreCheckedAgainstTheirClasses()
    {
        (string, string?)[] Edit(string path, params (string From, string To)[] edits)
        {
            var text = AngularShop.First(s => s.Path == path).Text;
            foreach (var (from, to) in edits) { Check.Contains(text, from, "the test's own text"); text = text.Replace(from, to); }
            return new[] { (path, (string?)text) };
        }
        (string, string) List(string body) => ("src/list.component.html", "<h1>List</h1>\n" + body + "\n");
        const string card = "src/card.component.ts", list = "src/list.component.ts", at = "src/list.component.html:2 ";

        Check.Equal(at + "uses ListComponent.add, which is no longer there", BreaksBetween(AngularShop, Edit(list, ("\n  add(order) {\n    this.orders.push(order)\n  }\n", "")), List("<b (click)=\"add(1)\">x</b>")), "a method that is gone");
        Check.Equal(at + "does not give CardComponent its size, which it asks for now", BreaksBetween(AngularShop, Edit(card, ("@Input() size", "@Input({ required: true }) size")), List("<app-card [order]=\"orders[0]\"></app-card>")), "an input that is needed now");
        Check.Equal("", BreaksBetween(AngularShop, Edit(card, ("@Input() size", "@Input({ required: true }) size")), List("<app-card [order]=\"orders[0]\" size=\"2\"></app-card>")), "an input that is given");
        Check.Contains(BreaksBetween(AngularShop, Edit(card, ("  @Output() picked = new EventEmitter<Order>()\n\n", ""), ("this.picked.emit(this.order)", "")), List("<app-card [order]=\"orders[0]\" (picked)=\"add($event)\"></app-card>")), "picked, which is no longer there", "an output that is gone");
        Check.Contains(BreaksBetween(AngularShop, Edit("src/order.ts", ("  note: string\n", "")), ("src/card.component.html", "<b (click)=\"pick()\">{{ order.total }}</b>\n<i>{{ order.note }}</i>\n")), "src/card.component.html:2 uses Order.note, which is no longer there", "a member of what is shown");
        // The class is found through the template, so a rename reaches into it.
        Check.Equal("", BreaksBetween(AngularShop, Edit(list, ("title = 'Orders'", "heading = 'Orders'")), List("<p *ngIf=\"title\">{{ title }}</p>")), "a property that is renamed");
        Check.Equal("", BreaksBetween(AngularShop, Edit(card, ("size = 1", "size = 2")), List("<app-card [order]=\"orders[0]\" [size]=\"3\"></app-card>")), "nothing that matters");
    }

    /// <summary>A page, and what it loads and names, in different features.</summary>
    public static void PagesAreCheckedAgainstWhatTheyUse()
    {
        string Check2((string Path, string? Text)[] lib, params (string Path, string Text)[] use) => BreaksBetween(Site, lib, use);
        string Was(string path) => Site.First(s => s.Path == path).Text;
        (string, string?)[] Edit(string path, string from, string to)
        {
            Check.Contains(Was(path), from, "the test's own text");
            return new[] { (path, (string?)Was(path).Replace(from, to)) };
        }
        (string, string) Page(string body) => ("new.html", Was("index.html").Replace("<p id=\"menu\">x</p>", body));
        var noScript = Edit("index.html", "<script src=\"app.js\"></script>\n", "").Append(("app.js", null)).ToArray();

        Check.Equal("new.html:4 uses app.js, which is no longer there", Check2(noScript, Page("<p>new</p>")), "a script that is gone");
        Check.Equal("new.html:7 has class card, which no style sheet names any more", Check2(Edit("site.css", ".card", ".panel"), Page("<p class=\"card\">new</p>")), "a class that is gone");
        Check.Equal("", Check2(Edit("site.css", ".card:hover", ".panel"), Page("<p class=\"card\">new</p>")), "another rule has the class");
        Check.Equal("", Check2(Edit("site.css", ".card", ".panel"), Page("<p class=\"tile\">new</p>")), "a class that never had a style");
        Check.Equal("new.html:7 uses save, which is no longer there", Check2(new[] { ("app.js", (string?)"function store(x, y, z) {\n  for (const a of y) z(a);\n}\n") }, Page("<p onclick=\"save(1)\">new</p>")), "a function that is gone");
        Check.Equal("app.js:5 looks for id menu, which no page that loads it has any more", Check2(Edit("index.html", " id=\"menu\"", ""), ("app.js", Was("app.js") + "function hide() {\n  document.getElementById(\"menu\").remove();\n}\n")), "an element that is gone");
        Check.Equal("Views/Orders/Pay.cshtml:2 uses Order.Name, which is called Title now", Check2(Edit("Order.cs", "Name { get; set; } = \"\";\n}\npublic class Other", "Title { get; set; } = \"\";\n}\npublic class Other"), ("Views/Orders/Pay.cshtml", "@model Shop.Order\n<input asp-for=\"Name\" />\n")), "a property of the model");
        Check.Equal("Views/Orders/Pay.cshtml:1 uses action OrdersController.Pay, which is no longer there", Check2(Edit("OrdersController.cs", "Pay()", "Charge()"), ("Views/Orders/Pay.cshtml", "<form asp-action=\"Pay\"></form>\n")), "an action");
        Check.Equal("Views/Orders/Pay.cshtml:1 uses _Line.cshtml, which is no longer there", Check2(new[] { ("Views/Shared/_Line.cshtml", (string?)null) }, ("Views/Orders/Pay.cshtml", "<partial name=\"_Line\" />\n")), "a partial view");
        Check.Equal("Use.razor:1 uses Card, which is no longer there", Check2(new[] { ("Card.razor", (string?)null) }, ("Use.razor", "<Card />\n")), "a component");
        Check.Equal("Use.razor:1 uses Card.Name, which is called Title now", Check2(Edit("Card.razor", "Name", "Title"), ("Use.razor", "<Card Name=\"x\" />\n")), "a parameter of a component");
        // Where nothing else has the name, a rename is carried over.
        Check.Equal("", Check2(Edit("Card.razor", "Amount", "Sum"), ("Use.razor", "<Card Amount=\"5\" />\n")), "a parameter that is renamed for good");
    }

    /// <summary>What a page needs comes with it, and nothing it does not need.</summary>
    public static void PagesBringWhatTheyLoad()
    {
        using var r = new TempRepo(("Readme.txt", "x\n"));
        r.Repo.FeatureNew("/main/Site");
        r.Repo.FeatureNew("/main/Other");
        r.Repo.Switch("/main/Site");
        foreach (var (path, text) in Site) r.Write(path, path == "index.html" ? text.Replace("<p id=\"menu\">", "<p id=\"menu\" class=\"card\" onclick=\"save(1)\">") : text);
        var first = r.Repo.Record("site");
        var page = first.Changes.Single(c => c.Ops.Any(o => o.Kind == OpKind.FileAdd && o.Path == "index.html"));
        r.Write("app.js", r.Read("app.js") + "function later() {\n  return 2;\n}\n");
        r.Write("site.css", r.Read("site.css") + "h1 {\n  margin: 0;\n}\n");
        r.Repo.Record("later");

        r.Repo.Switch("/main/Other");
        r.Repo.Pull("/main/Site", null, new[] { page.Id });
        Check.Contains(r.Read("app.js"), "function save", "the script the page loads, with what it calls");
        Check.NotContains(r.Read("app.js"), "later", "not what was added since");
        Check.Contains(r.Read("site.css"), "body {", "rules for every page");
        Check.Contains(r.Read("site.css"), ".card:hover", "the rules for its classes");
        Check.NotContains(r.Read("site.css"), ".wide", "no other rules");
        Check.NotContains(r.Read("site.css"), "h1", "nor later ones");
        Check.True(!File.Exists(Path.Combine(r.Dir, "Order.cs")), "nothing of the rest");

        // Renames reach the code in a page, each in its own language.
        r.Repo.Switch("/main/Site");
        r.Repo.FeatureNew("/main/Site/Use");
        r.Repo.Switch("/main/Site/Use");
        r.Write("Views/Orders/Index.cshtml", "@model Shop.Order\n<b onclick=\"Total(1)\">@Model.Total</b>\n");
        r.Repo.Record("use");
        r.Repo.Switch("/main/Site");
        r.Write("Order.cs", r.Read("Order.cs").Replace("Total", "Sum"));
        r.Repo.Record("rename");
        r.Repo.Switch("/main/Site/Use");
        Check.Contains(r.Read("Views/Orders/Index.cshtml"), "onclick=\"Total(1)\">@Model.Sum<", "only in the C# of the view");
    }

    /// <summary>The tables of supported languages say what the grammars do.</summary>
    public static void DocumentationNamesEveryLanguage()
    {
        foreach (var doc in new[] { "README.md", "AGENTS.md" })
        {
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Docs", doc)).ReplaceLineEndings("\n");
            var from = text.IndexOf("# Supported languages\n", StringComparison.Ordinal);
            Check.True(from >= 0, doc + " has the table");
            var rows = text[from..].Split('\n').SkipWhile(l => !l.StartsWith("|---", StringComparison.Ordinal)).Skip(1).TakeWhile(l => l.StartsWith('|')).Select(l => l.Split('|').Select(c => c.Trim()).ToArray()).ToList();
            var all = LanguageRegistry.Default.All.ToList();
            Check.Equal(all.Count, rows.Count, doc + ": languages");
            foreach (var l in all)
            {
                var row = rows.SingleOrDefault(r => r[2].Split(' ').ToHashSet().SetEquals(l.Spec.Extensions));
                Check.True(row != null, $"{doc} has a row for {l.Name} with {string.Join(" ", l.Spec.Extensions)}");
                Check.Equal(new VersionControl.Resolve.ResolveRules(l.Name, l.Grammar).ChecksTypes, row![^2].StartsWith("types", StringComparison.Ordinal), $"{doc}, {l.Name}: checks types");
            }
        }
    }
}
