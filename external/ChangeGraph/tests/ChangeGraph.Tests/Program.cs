using ChangeGraph.Engine;
using ChangeGraph.Model;
using ChangeGraph.Storage;
using ChangeGraph.Syntax;
using ChangeGraph.Syntax.Grammar;
using ChangeGraph.Text;

namespace ChangeGraph.Tests;

/// <summary>Minimal test runner: each public static void method in <see cref="Tests"/> is a test.</summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var tests = typeof(Tests).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(m => m.ReturnType == typeof(void) && m.GetParameters().Length == 0)
            .Where(m => args.Length == 0 || args.Any(a => m.Name.Contains(a, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(m => m.MetadataToken).ToList();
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

    /// <summary>A teammate's repository: a clone of <paramref name="url"/>.</summary>
    public static TempRepo CloneOf(string url)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cgtest-" + Guid.NewGuid().ToString("N")[..8]);
        return new TempRepo(dir, Repository.Clone(url, dir));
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

public static class Tests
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
        Check.Throws<CgException>(() => r.Repo.FeatureNew("Missing/Child"), "parent must exist");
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
        ChangeGraph.Syntax.Grammar.GrammarOutline.Histogram = new();
        foreach (var f in files) UnitExtractor.Parse(Path.GetFileName(f.Path), f.Text, LanguageRegistry.Default); // warm up
        foreach (var (k, v) in ChangeGraph.Syntax.Grammar.GrammarOutline.Histogram.OrderByDescending(x => x.Value).Take(12)) Console.WriteLine($"    {k,-30} {v,9:N0}");
        ChangeGraph.Syntax.Grammar.GrammarOutline.Histogram = null;
        ChangeGraph.Syntax.Grammar.GrammarOutline.LexTicks = ChangeGraph.Syntax.Grammar.GrammarOutline.ParseTicks = 0;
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
        var cn = ChangeGraph.Syntax.Grammar.GrammarOutline.Counters;
        Console.WriteLine($"  calls {cn.Calls / 6:N0} computed {cn.Computed / 6:N0} derive {cn.Derive / 6:N0}; recognize {Ms(cn.RecognizeTicks) * 5 / 6:F1} ms, derive {Ms(cn.DeriveTicks) * 5 / 6:F1} ms");
        Console.WriteLine($"  lexing {Ms(ChangeGraph.Syntax.Grammar.GrammarOutline.LexTicks):F1} ms, parsing {Ms(ChangeGraph.Syntax.Grammar.GrammarOutline.ParseTicks):F1} ms (grammar languages only)");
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
        Check.True(languages.Count >= 20, $"grammars found: {languages.Count}");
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
    private sealed class TempFolder(string prefix) : IDisposable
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

    private static bool NoGit()
    {
        if (ChangeGraph.Remote.GitRepo.Available) return false;
        Console.WriteLine("      (skipped: git is not installed)");
        return true;
    }

    /// <summary>
    /// Two teammates record into the same feature at the same time; push and fetch combine their
    /// work. Editing the same method on both sides is an ordinary ChangeGraph conflict.
    /// </summary>
    public static void Teammates_share_work_through_a_git_remote()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        alice.Repo.RemoteAdd("origin", remote);
        var first = alice.Repo.Push();
        Check.True(first.Lines.Any(l => l.Contains("release r0 went to main first")), "an empty remote gets main first: " + string.Join(" | ", first.Lines));
        Check.Contains(Git(null, "--git-dir=" + remote, "log", "-1", "--format=%B", "r0"), "ChangeGraph-Release: r0", "r0 is on main, tagged");
        Check.Contains(Git(null, "--git-dir=" + remote, "for-each-ref", "--format=%(refname)"), "refs/heads/cg-data", "the data is on the cg-data branch");
        var mainRoots = Git(null, "--git-dir=" + remote, "rev-list", "--max-parents=0", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var dataRoots = Git(null, "--git-dir=" + remote, "rev-list", "--max-parents=0", "cg-data").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Check.True(!mainRoots.Intersect(dataRoots).Any(), "cg-data and main share no history (no pull request between them)");
        Git(null, "--git-dir=" + remote, "symbolic-ref", "HEAD", "refs/heads/cg-data");
        Check.True(alice.Repo.Push().Lines.Any(l => l.StartsWith("warning: origin's default branch is cg-data")), "a cg-data default branch is pointed out");
        Git(null, "--git-dir=" + remote, "symbolic-ref", "HEAD", "refs/heads/main");
        using var bob = TempRepo.CloneOf(remote);
        Check.Equal("main", bob.Repo.Head, "a clone starts on main");
        Check.Equal(alice.Read("Calc.cs"), bob.Read("Calc.cs"), "a clone has the same files");
        Check.Equal(alice.Repo.Store.GetRelease("r0").SnapshotHash, bob.Repo.Store.GetRelease("r0").SnapshotHash, "and the same r0");

        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("checked add");
        alice.Repo.Push();
        bob.Edit("Calc.cs", "a - b;", "checked(a - b);");
        bob.Record("checked sub");
        bob.Repo.Push(); // merges alice's change first
        Check.Contains(bob.Read("Calc.cs"), "checked(a + b)", "bob got alice's change while pushing");
        Check.Contains(bob.Read("Calc.cs"), "checked(a - b)", "bob kept his own");
        var fetched = alice.Repo.Fetch();
        Check.True(fetched.Changed, "alice fetches something");
        Check.Contains(alice.Read("Calc.cs"), "checked(a - b)", "alice got bob's change");
        Check.Equal(2, alice.Repo.Store.GetFeature("main").Changes.Count, "main has both recordings");
        Check.Clean(alice);
        Check.Equal("Already up to date.", alice.Repo.Fetch().Lines.Single(), "nothing more to fetch");

        // Same method, both sides: a conflict in the feature, resolved like any other.
        alice.Edit("Calc.cs", "checked(a + b)", "a + b + 0");
        alice.Record("alice's add");
        alice.Repo.Push();
        bob.Edit("Calc.cs", "checked(a + b)", "b + a");
        bob.Record("bob's add");
        bob.Repo.Push();
        Check.True(bob.Repo.Status().Conflicts.Count == 1, "concurrent edits of Add conflict");
        alice.Repo.Fetch();
        Check.True(alice.Repo.Status().Conflicts.Count == 1, "alice sees the same conflict");

        // Alice resolves it; the resolution reaches bob too.
        alice.Write("Calc.cs", CalcCs.Replace("a + b;", "a + b + 0;").Replace("a - b;", "checked(a - b);"));
        alice.Record("resolve Add");
        Check.True(alice.Repo.Status().Conflicts.Count == 0, "resolved for alice");
        alice.Repo.Push();

        // Unrecorded edits are never overwritten by a fetch.
        bob.Repo.Discard();
        bob.Edit("Calc.cs", "public class Calc", "public sealed class Calc");
        Check.Throws<CgException>(() => bob.Repo.Fetch(), "fetch refuses to overwrite unrecorded edits");
        Check.Contains(bob.Read("Calc.cs"), "sealed", "bob's edit is untouched");
        bob.Repo.Discard();
        bob.Repo.Fetch();
        Check.True(bob.Repo.Status().Conflicts.Count == 0, "the resolution reached bob");
        Check.Contains(bob.Read("Calc.cs"), "a + b + 0", "with alice's resolved code");
    }

    /// <summary>
    /// For a short while the data was kept at the hidden ref refs/cg/data: it is still read, and the
    /// next push moves it back to the cg-data branch.
    /// </summary>
    public static void Data_at_the_hidden_ref_moves_back_to_the_cg_data_branch()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        alice.Repo.RemoteAdd("origin", remote);
        alice.Repo.Push();
        Git(null, "--git-dir=" + remote, "symbolic-ref", "HEAD", "refs/heads/main");
        Git(null, "--git-dir=" + remote, "update-ref", "refs/cg/data", "refs/heads/cg-data");
        Git(null, "--git-dir=" + remote, "update-ref", "-d", "refs/heads/cg-data");

        using var bob = TempRepo.CloneOf(remote);
        Check.Equal(alice.Read("Calc.cs"), bob.Read("Calc.cs"), "a clone reads the hidden ref");
        var pushed = bob.Repo.Push();
        Check.True(pushed.Lines.Any(l => l.StartsWith("Moved ChangeGraph's data")), "the push says it moved the data: " + string.Join(" | ", pushed.Lines));
        var refs = Git(null, "--git-dir=" + remote, "for-each-ref", "--format=%(refname)");
        Check.Contains(refs, "refs/heads/cg-data", "the data is on the branch again");
        Check.NotContains(refs, "refs/cg/data", "the hidden ref is gone");

        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("checked add");
        alice.Repo.Push();
        bob.Repo.Fetch();
        Check.Contains(bob.Read("Calc.cs"), "checked(a + b)", "and sharing goes on through it");
    }

    /// <summary>
    /// Operations that change features, releases or status are shared through cg-data, so the team
    /// sees them and they survive a lost computer; switching features, fetch and push are left out.
    /// </summary>
    public static void Operations_that_change_shared_state_are_shared()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        alice.Repo.RemoteAdd("origin", remote);
        alice.Feature("Mul");
        alice.Edit("Calc.cs", "    public int Sub", "    public int Mul(int a, int b) => a * b;\n\n    public int Sub");
        alice.Record("add Mul");
        alice.Repo.Switch("/main");
        alice.Repo.Switch("/Mul");
        alice.Repo.Push();

        var message = Git(null, "--git-dir=" + remote, "log", "-1", "--format=%B", "cg-data");
        Check.Contains(message, "record", "the push commit lists the recording");
        Check.Contains(message, "feature new", "and the new feature");
        Check.NotContains(message, " switch ", "but not the switches");
        var me = Repository.DefaultAuthor;
        Check.True(Git(null, "--git-dir=" + remote, "ls-tree", "-r", "--name-only", "cg-data").Contains("oplog/"), "kept per person under oplog/");

        using var bob = TempRepo.CloneOf(remote);
        var log = bob.Repo.TeamLog();
        Check.True(log.Any(o => o.Command == "record" && o.Description.Contains("add Mul") && o.Author == Repository.DefaultAuthor), "bob sees alice's recording: " +
                   string.Join(" | ", log.Select(o => $"{o.Author} {o.Command} {o.Description}")));
        Check.True(log.Any(o => o.Command == "init"), "and the init");
        Check.True(log.All(o => o.Command is not ("switch" or "fetch" or "push" or "remote add")), "no switches, fetches, pushes or remote setup: " +
                                                                                                 string.Join(", ", log.Select(o => o.Command)));
        Check.True(log.Single(o => o.Command == "record").Changed.Contains("feature Mul"), "each says what it changed");

        // A teammate's operations come back with a fetch; your own come back on a new computer.
        bob.Repo.FeatureNew("/Div");
        bob.Repo.Push();
        alice.Repo.Fetch();
        Check.True(alice.Repo.TeamLog().Any(o => o.Command == "feature new" && o.Description.Contains("Div")), "alice sees bob's feature");
        using var aliceAgain = TempRepo.CloneOf(remote);
        Check.True(aliceAgain.Repo.TeamLog().Count(o => o.Author == me && o.Command == "record") == 1, "alice's history survives on a new computer");
        var every = aliceAgain.Repo.EveryOperation();
        Check.True(every.Count(o => o.Command == "switch") >= 2, "the full log is there too, switches included");

        // ... and can be used there: revert one operation, or restore to a point.
        var record = every.Single(o => o.Command == "record");
        var recorded = alice.Repo.Store.GetFeature("Mul").Changes.ToList();
        Check.True(recorded.Count > 0, "Mul has alice's recording");
        aliceAgain.Repo.OpRevert(record.Id);
        Check.True(!aliceAgain.Repo.Store.GetFeature("Mul").Changes.Any(recorded.Contains), "reverting it on the new computer takes the recording out");
        aliceAgain.Repo.Undo();
        Check.True(recorded.All(aliceAgain.Repo.Store.GetFeature("Mul").Changes.Contains), "undo puts it back");
        var created = every.Single(o => o.Command == "feature new" && o.Description.Contains("Mul"));
        aliceAgain.Repo.OpRestore(created.Id);
        Check.True(aliceAgain.Repo.Store.HasFeature("Mul") && aliceAgain.Repo.Store.GetFeature("Mul").Changes.Count == 0,
                   "restoring to just after Mul was created");
        Check.True(aliceAgain.Repo.Remotes().Single().Synced != null, "and the remote's sync state is kept");
        aliceAgain.Repo.Push();
        alice.Repo.Fetch();
        Check.True(alice.Repo.Store.GetFeature("Mul").Changes.Count == 0, "a push shares the result like any edit");
    }

    /// <summary>A change withdrawn on one side stays withdrawn; a concurrent recording on the other is kept.</summary>
    public static void Withdrawn_changes_stay_withdrawn_after_a_sync()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        alice.Repo.RemoteAdd("origin", remote);
        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        var x = alice.Record("checked add").Changes.Single();
        alice.Repo.Push();
        using var bob = TempRepo.CloneOf(remote);
        alice.Repo.Withdraw(x.Id);
        alice.Repo.Push();
        bob.Edit("Calc.cs", "a - b;", "checked(a - b);");
        var y = bob.Record("checked sub").Changes.Single();
        bob.Repo.Fetch();
        var main = bob.Repo.Store.GetFeature("main").Changes;
        Check.True(!main.Contains(x.Id), "the withdrawn change is gone");
        Check.True(main.Contains(y.Id), "the concurrent recording is kept");
        Check.NotContains(bob.Read("Calc.cs"), "checked(a + b)", "and its code with it");
        bob.Repo.Push();
        alice.Repo.Fetch();
        Check.True(!alice.Repo.Store.GetFeature("main").Changes.Contains(x.Id), "a later sync does not bring it back");
        Check.True(alice.Repo.Store.GetFeature("main").Changes.Contains(y.Id), "alice has bob's change");

        // Undo of a fetch puts the previous state back, and the next fetch brings it again.
        bob.Edit("Calc.cs", "public class", "public sealed class");
        bob.Record("seal");
        bob.Repo.Push();
        alice.Repo.Fetch();
        Check.Contains(alice.Read("Calc.cs"), "sealed", "fetched");
        alice.Repo.Undo();
        Check.NotContains(alice.Read("Calc.cs"), "sealed", "undone");
        alice.Repo.Fetch();
        Check.Contains(alice.Read("Calc.cs"), "sealed", "fetched again after the undo");
    }

    /// <summary>
    /// Releases go to main as one commit each, tagged; a commit made on main with plain git blocks
    /// the next publish until it is imported; files ChangeGraph does not manage are kept.
    /// </summary>
    public static void Releases_publish_to_main_and_git_commits_import()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs), ("README.md", "# Demo\n"));
        alice.Repo.RemoteAdd("origin", remote);
        var p0 = alice.Repo.ReleasePublish("r0");
        Check.True(p0.Pushed, "r0 published");
        Check.Equal(CalcCs, Git(null, "--git-dir=" + remote, "show", "r0:Calc.cs"), "the tag has the release's files");
        Check.Contains(Git(null, "--git-dir=" + remote, "log", "-1", "--format=%B", "main"), "ChangeGraph-Release: r0", "the commit says which release");
        Check.True(!alice.Repo.ReleasePublish("r0").Pushed, "publishing again changes nothing");

        // Someone fixes something on main with plain git, and adds a binary file.
        using var workFolder = new TempFolder("cgwork-");
        var work = workFolder.Path;
        Git(null, "clone", "--quiet", "--branch", "main", remote, work);
        File.WriteAllText(Path.Combine(work, "Calc.cs"), CalcCs.Replace("a - b;", "checked(a - b);"));
        File.WriteAllBytes(Path.Combine(work, "logo.png"), new byte[] { 0x89, 0x50, 0x4E, 0x47, 0, 0, 0, 1, 2, 3 });
        Git(work, "add", "-A");
        Git(work, "commit", "--quiet", "-m", "hotfix: checked Sub");
        Git(work, "push", "--quiet", "origin", "main");

        alice.Feature("Mul");
        alice.Edit("Calc.cs", "    public int Sub", "    public int Mul(int a, int b) => a * b;\n\n    public int Sub");
        alice.Record("add Mul");
        alice.Repo.ReleaseCreate("r1", new[] { "/Mul" });
        Check.Throws<CgException>(() => alice.Repo.ReleasePublish("r1"), "a commit not from ChangeGraph blocks publishing");

        var imported = alice.Repo.Import("origin/main", "/hotfix");
        Check.Equal(2, imported.Changes.Count, "the hotfix becomes two changes: the edit, and the binary file, recorded whole");
        Check.True(imported.Changes.Any(c => c.Ops.Any(o => o.Path == "logo.png")), "the binary file is one of them");
        Check.Contains(imported.Changes[0].Intent, "hotfix: checked Sub", "with the commit's message as intent");
        Check.Equal("Plain Git", imported.Changes[0].Author, "and its author");
        Check.Equal(0, alice.Repo.Import("origin/main", "/hotfix").Changes.Count, "importing again finds nothing new");
        Check.Throws<CgException>(() => alice.Repo.ReleasePublish("r1"), "a release without the imported change would undo it");

        alice.Repo.ReleaseCreate("r2", new[] { "/Mul", "/hotfix" });
        var p2 = alice.Repo.ReleasePublish("r2");
        Check.True(p2.Pushed, "r2 published");
        var calc = Git(null, "--git-dir=" + remote, "show", "r2:Calc.cs");
        Check.Contains(calc, "checked(a - b)", "r2 has the hotfix");
        Check.Contains(calc, "Mul(", "and Mul");
        Check.True(Git(null, "--git-dir=" + remote, "ls-tree", "--name-only", "r2").Contains("logo.png"), "the binary file is released with the hotfix");
        Check.Equal(3, Git(null, "--git-dir=" + remote, "rev-list", "--count", "main").Trim() switch { var c => int.Parse(c) }, "r0, the hotfix, r2");

        // Feature branches: on the base release's commit, for pull requests.
        var fp = alice.Repo.FeaturePublish("/Mul");
        Check.Equal("cg/Mul/_", fp.Branch, "branch name");
        Check.Equal(Git(null, "--git-dir=" + remote, "rev-parse", "r0").Trim(),
            Git(null, "--git-dir=" + remote, "merge-base", "cg/Mul/_", "main").Trim(), "the branch starts at its base release");
        Check.Contains(Git(null, "--git-dir=" + remote, "show", "cg/Mul/_:Calc.cs"), "Mul(", "with the feature's files");
        Check.True(!alice.Repo.FeaturePublish("/Mul").Pushed, "nothing new: no commit");
        Check.Equal("cg/A/Sub1/_", Repository.BranchFor("A/Sub1"), "nested features");

        // push keeps published feature branches up to date.
        alice.Edit("Calc.cs", "a * b;", "checked(a * b);");
        alice.Record("checked Mul");
        var pushed = alice.Repo.Push();
        Check.True(pushed.Lines.Any(l => l == "Updated cg/Mul/_."), "push updated cg/Mul/_: " + string.Join(" | ", pushed.Lines));
        Check.Contains(Git(null, "--git-dir=" + remote, "show", "cg/Mul/_:Calc.cs"), "checked(a * b)", "with the new recording");
    }

    /// <summary>
    /// Features publish as cg/&lt;path&gt;/_, so a feature and its sub-features can all be published;
    /// branches named the ways earlier versions did (cg/A--Sub, cg/A/Sub) are renamed, keeping history.
    /// </summary>
    public static void Nested_features_publish_as_branch_paths()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        alice.Repo.RemoteAdd("origin", remote);
        alice.Repo.ReleasePublish("r0");
        alice.Repo.Switch("/main");
        alice.Repo.FeatureNew("Feature1");
        alice.Repo.Switch("Feature1");
        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("checked add");

        var p = alice.Repo.FeaturePublish("/main/Feature1");
        Check.Equal("cg/main/Feature1/_", p.Branch, "the branch is the feature's path plus /_");
        Check.Contains(Git(null, "--git-dir=" + remote, "show", "cg/main/Feature1/_:Calc.cs"), "checked(a + b)", "with its files");
        var parent = alice.Repo.FeaturePublish("/main");
        Check.Equal("cg/main/_", parent.Branch, "the parent can be published too");

        // Branches published the old ways are renamed, keeping their history.
        foreach (var oldName in new[] { "cg/main--Feature1", "cg/main/Feature1" })
        {
            var tip = Git(null, "--git-dir=" + remote, "rev-parse", "cg/main/Feature1/_").Trim();
            Git(null, "--git-dir=" + remote, "update-ref", "-d", "refs/heads/cg/main/Feature1/_");
            Git(null, "--git-dir=" + remote, "update-ref", "refs/heads/" + oldName, tip);
            alice.Edit("Calc.cs", oldName.Contains("--") ? "a - b;" : "public class", oldName.Contains("--") ? "checked(a - b);" : "public sealed class");
            alice.Record("another edit");
            var pushed = alice.Repo.Push();
            Check.True(pushed.Lines.Any(l => l.Contains("Updated cg/main/Feature1/_")), $"push republishes it ({oldName}): " + string.Join(" | ", pushed.Lines));
            var heads = Git(null, "--git-dir=" + remote, "for-each-ref", "--format=%(refname)", "refs/heads/cg");
            Check.NotContains(heads, "refs/heads/" + oldName + "\n", $"the old branch {oldName} is gone");
            Git(null, "--git-dir=" + remote, "merge-base", "--is-ancestor", tip, "cg/main/Feature1/_"); // throws unless history continues
        }
        Check.True(alice.Repo.Import("origin/main", "/hotfix").Changes.Count == 0, "importing still works with the renamed branches about");
    }

    /// <summary>
    /// Renaming a feature moves its sub-features, the current feature, pulls from it and its published
    /// branch; deleting one is refused while it holds the current feature, has sub-features (without
    /// -r) or the only copy of recorded work (without --force), and its branch goes at the next push.
    /// </summary>
    public static void Features_can_be_renamed_and_deleted()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        alice.Repo.RemoteAdd("origin", remote);
        alice.Repo.ReleasePublish("r0");
        alice.Feature("main/F1");
        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("checked add");
        alice.Feature("main/F1/Sub");
        alice.Edit("Calc.cs", "a - b;", "checked(a - b);");
        alice.Record("checked sub");
        alice.Feature("Other", switchTo: false);
        alice.Repo.Pull("/main/F1", "Add", null, "/Other", false);
        alice.Repo.FeaturePublish("/main/F1");
        alice.Repo.Push();
        using var bob = TempRepo.CloneOf(remote);

        // Rename.
        Check.Throws<CgException>(() => alice.Repo.FeatureRename("/main/F1", "x/y"), "only the last part can change");
        var r = alice.Repo.FeatureRename("/main/F1", "Fast");
        Check.Equal("main/Fast", r.To, "renamed");
        Check.True(alice.Repo.Store.HasFeature("main/Fast/Sub") && !alice.Repo.Store.HasFeature("main/F1"), "the sub-feature moved with it");
        Check.Equal("main/Fast/Sub", alice.Repo.Head, "and the current feature");
        Check.Clean(alice);
        Check.True(alice.Repo.Store.GetFeature("Other").Pulls.All(p => p.From == "main/Fast"), "pulls name the new feature");
        alice.Repo.Push();
        var heads = Git(null, "--git-dir=" + remote, "for-each-ref", "--format=%(refname)", "refs/heads/cg");
        Check.Contains(heads, "refs/heads/cg/main/Fast/_", "the published branch has the new name");
        Check.NotContains(heads, "refs/heads/cg/main/F1/", "and the old one is gone");
        bob.Repo.Fetch();
        Check.True(bob.Repo.Store.HasFeature("main/Fast/Sub") && !bob.Repo.Store.HasFeature("main/F1"), "bob sees the rename");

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
        alice.Repo.Push();
        Check.NotContains(Git(null, "--git-dir=" + remote, "for-each-ref", "--format=%(refname)", "refs/heads/cg"), "cg/main/Fast", "its branch is removed at the push");
        bob.Repo.Fetch();
        Check.True(!bob.Repo.Store.HasFeature("main/Fast") && !bob.Repo.Store.HasFeature("main/Fast/Sub"), "bob sees the deletion");
    }

    /// <summary>Repositories started separately cannot be mixed; a clashing release name is renamed locally.</summary>
    public static void Unrelated_repositories_and_release_name_clashes()
    {
        if (NoGit()) return;
        using var remoteFolder = BareRemote();
        var remote = remoteFolder.Path;
        using var alice = new TempRepo(("Calc.cs", CalcCs));
        alice.Repo.RemoteAdd("origin", remote);
        alice.Repo.Push();
        using var carol = new TempRepo(("Calc.cs", CalcCs));
        carol.Repo.RemoteAdd("origin", remote);
        Check.Throws<CgException>(() => carol.Repo.Push(), "a separately started repository is refused");

        using var bob = TempRepo.CloneOf(remote);
        alice.Edit("Calc.cs", "a + b;", "checked(a + b);");
        alice.Record("checked add");
        alice.Repo.ReleaseCreate("r1", new[] { "/main" });
        alice.Repo.Push();
        bob.Edit("Calc.cs", "a - b;", "checked(a - b);");
        bob.Record("checked sub");
        bob.Repo.ReleaseCreate("r1", new[] { "/main" });
        var fetched = bob.Repo.Fetch();
        Check.True(fetched.Lines.Any(l => l.Contains("yours is now 'r1-local'")), "told about the rename: " + string.Join(" | ", fetched.Lines));
        Check.True(bob.Repo.Store.HasRelease("r1-local"), "bob's release is renamed");
        Check.Equal(alice.Repo.Store.GetRelease("r1").SnapshotHash, bob.Repo.Store.GetRelease("r1").SnapshotHash, "r1 is alice's");
        bob.Repo.Push();
        alice.Repo.Fetch();
        Check.True(alice.Repo.Store.HasRelease("r1-local"), "the renamed release is shared too");
    }

    /// <summary>
    /// Re-opened classes, repeated extensions and reassigned variables share a name but are separate
    /// units: removing or re-adding one must not shift identities onto its namesakes or link them.
    /// </summary>
    public static void Same_named_siblings_stay_separate()
    {
        const string text = "class A\n  def one\n  end\nend\n\nclass A\n  def two\n  end\nend\n\nclass A\n  def three\n  end\nend\n";
        using var r = new TempRepo(("a.rb", text));
        Check.Equal(3, r.Repo.SnapshotOf(r.Repo.Head).Units.Values.Count(u => u.Kind == "class"), "three classes on import");
        var lines = text.Split('\n');
        foreach (var (from, to) in new[] { (0, 4), (5, 9), (10, 14) })
        {
            r.Write("a.rb", string.Join("\n", lines.Where((_, i) => i < from || i > to)));
            r.Record("remove");
            Check.True(r.Repo.DirtyFiles().Count == 0, $"drift after removing lines {from + 1}-{to + 1}");
            r.Write("a.rb", text);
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
        Check.Equal(rel.Release.SnapshotHash, again.Release.SnapshotHash, "same composition, same hash");
        Directory.Delete(outDir, true);
    }

    // ---- binary files ----------------------------------------------------------------------------

    private static readonly byte[] Png1 = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 1, 2, 3 };
    private static readonly byte[] Png2 = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 9, 9 };
    private static readonly byte[] Png3 = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 7, 7, 7, 7 };

    private static string BinaryDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cgtest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "index.html"), "<h1>Shop</h1>\n");
        return dir;
    }

    private static void Bytes(string dir, string path, byte[] expected, string what)
        => Check.True(File.ReadAllBytes(Path.Combine(dir, path)).AsSpan().SequenceEqual(expected), what);

    public static void Binary_files_are_recorded_whole_and_written_back_byte_for_byte()
    {
        var dir = BinaryDir();
        File.WriteAllBytes(Path.Combine(dir, "logo.png"), Png1);
        try
        {
            var repo = Repository.Init(dir, author: "test");
            Check.True(repo.Store.GetRelease("r0").Files.ContainsKey("logo.png"), "the original code has the image");
            repo.FeatureNew("/main/A");
            repo.Switch("/main/A");
            File.WriteAllBytes(Path.Combine(dir, "icon.png"), Png2);
            File.WriteAllBytes(Path.Combine(dir, "logo.png"), Png3);
            repo.Record("New icon, new logo", "test");
            Check.Equal(0, repo.DirtyFiles().Count, "nothing left to record");

            repo.Switch("/main");
            Check.True(!File.Exists(Path.Combine(dir, "icon.png")), "main has no icon");
            Bytes(dir, "logo.png", Png1, "main has the original logo");
            repo.Switch("/main/A");
            Bytes(dir, "icon.png", Png2, "A's icon is back");
            Bytes(dir, "logo.png", Png3, "A's logo is back");

            repo.ReleaseCreate("r1", new[] { "/main/A" });
            var outDir = dir + "-out";
            repo.Export("r1", outDir);
            Bytes(outDir, "icon.png", Png2, "exported icon");
            Directory.Delete(outDir, true);
        }
        finally { Delete(dir); }
    }

    public static void Binary_files_from_before_they_were_recorded_are_adopted_once_as_original_files()
    {
        var dir = BinaryDir();
        try
        {
            var repo = Repository.Init(dir, author: "test");
            repo.FeatureNew("/main/A");
            repo.Switch("/main/A");
            // As a repository made before binary files were recorded: an image no change holds.
            File.WriteAllBytes(Path.Combine(dir, "logo.png"), Png1);
            File.Delete(Path.Combine(dir, RepoStore.DirName, "binaries"));

            var opened = Repository.Open(dir);
            var main = opened.Store.GetFeature("main");
            Check.True(main.Changes.Select(opened.Store.GetChange).Any(c => c.Origin == "(import)" && c.Ops.Any(o => o.Path == "logo.png")),
                "main holds the image as an original file");
            Check.Equal(0, opened.DirtyFiles().Count, "and the folder matches");
            var count = opened.Store.AllChanges().Count();
            Check.Equal(count, Repository.Open(dir).Store.AllChanges().Count(), "adopted once");

            opened.Switch("/main");
            Bytes(dir, "logo.png", Png1, "main keeps the image");
        }
        finally { Delete(dir); }
    }

    public static void A_features_own_files_leave_out_what_it_only_pulled_in()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Write("a.txt", "from A\n");
        r.Record("A's file");
        r.Feature("B");
        r.Repo.Pull("/A", null, r.Repo.Store.GetFeature("A").Changes, "/B");
        r.Write("b.txt", "from B\n");
        r.Record("B's file");

        var b = r.Repo.Store.GetFeature("B");
        var own = r.Repo.OwnFiles(b, r.Repo.SnapshotOf("B"), "r0");
        Check.Equal("Invoice.cs, b.txt", string.Join(", ", own.Keys), "the base release's files and B's own");

        r.Write("a.txt", "from A\nand B\n");
        r.Record("B edits A's file");
        own = r.Repo.OwnFiles(r.Repo.Store.GetFeature("B"), r.Repo.SnapshotOf("B"), "r0");
        Check.Equal("from A\nand B\n", own["a.txt"], "a file B edits is B's work too, as B has it");
    }

    public static void Work_is_never_pulled_into_a_feature_above_it()
    {
        using var r = new TempRepo(("Invoice.cs", Invoice));
        r.Feature("A");
        r.Feature("A/Sub");
        r.Edit("Invoice.cs", "return Total(amount);", "return Total(amount) + 1;");
        r.Record("sub's edit");
        var ids = r.Repo.Store.GetFeature("A/Sub").Changes;
        try
        {
            r.Repo.Pull("/A/Sub", null, ids, "/A");
            throw new Exception("pulling up into the parent: expected CgException");
        }
        catch (CgException e) { Check.Contains(e.Message, "every feature under /A would get its work", "says why"); }
        Check.Equal(0, r.Repo.Store.GetFeature("A").Changes.Count, "the parent took nothing in");
    }

    private static void Delete(string dir)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
        catch { /* best effort */ }
    }
}
