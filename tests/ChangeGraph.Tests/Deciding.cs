using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>What people know better: dependencies that are none, those no code shows, and breaks that are none.</summary>
public static partial class Tests
{
    private const string TillCs = "namespace S;\npublic class Till\n{\n    public int Pay(dynamic order)\n    {\n        return order.Refund();\n    }\n}\n";

    /// <summary>/cta has a Pay that seems to use Refund, and a table it does not say a word about.</summary>
    private static TempRepo Shop()
    {
        var r = new TempRepo(("Shop.cs", "namespace S;\npublic class Shop\n{\n    public string Name() => \"shop\";\n}\n"));
        r.Feature("cta");
        r.Write("Billing.cs", "namespace S;\npublic class Billing\n{\n    public int Refund(int id) => -id;\n}\n");
        r.Record("Billing");
        r.Write("Till.cs", TillCs);
        r.Write("pays.sql", "create table pays(id int);\n");
        r.Record("Till");
        return r;
    }

    private static string Refused(Action act)
    {
        try { act(); }
        catch (CgException e) { return e.Message; }
        return "";
    }

    private static string Pulled(PullPreview p) => string.Join(", ", p.Changes.Select(c => c.Summary).Order(StringComparer.Ordinal));

    public static void WhatIsDecidedCountsWhereverDependenciesDo()
    {
        if (NoGit()) return;
        using var r = Shop();
        Check.Contains(Pulled(r.Repo.Pull("/cta", "Pay", null, "/main", true)), "add method Refund", "cg takes the name for a use");
        Check.Contains(Refused(() => r.Repo.Deny("Pay", "Refund", " ")), "Say why", "a reason is asked for");
        Check.Contains(Refused(() => r.Repo.Deny("Pay", "Shop.Name", "x")), "nothing to deny", "what cg does not think cannot be denied");
        Check.Contains(Refused(() => r.Repo.Deny("Pay", "Till", "x")), "one is inside the other", "nor what it is in");
        Check.Contains(Refused(() => r.Repo.Deny("Nowhere", "Refund", "x")), "Nothing is called 'Nowhere'", "nor what is not there");

        var no = r.Repo.Deny("Pay", "Billing.Refund", "order is\n a parcel").Decision;
        Check.Equal("order is a parcel", no.Reason, "the reason is one line");
        r.Repo.Require("Pay", "pays.sql", "writes to it");
        var p = r.Repo.Pull("/cta", "Pay", null, "/main", true);
        Check.True(!Pulled(p).Contains("Refund", StringComparison.Ordinal) && Pulled(p).Contains("add table pays", StringComparison.Ordinal), "a pull goes by both: " + Pulled(p));
        Check.Equal("add method Refund: order is a parcel", string.Join("; ", p.LeftOut.Select(l => $"{l.Other.Summary}: {l.By.Reason}")), "and says what it left out");
        Check.True(p.Decided.Count > 0, "and what it brought");

        // A class stands for all that is in it.
        var wide = r.Repo.Deny("Till", "Billing", "other money");
        Check.True(wide.Replaced.Count == 0 && !Pulled(r.Repo.Pull("/cta", "Pay", null, "/main", true)).Contains("Refund", StringComparison.Ordinal), "a class");
        r.Repo.TakeBack(wide.Decision.Id, "too wide");
        Check.Contains(Refused(() => r.Repo.TakeBack(wide.Decision.Id, "again")), "no longer holds", "only once");

        // Withdrawing: what is not needed can go, what is needed cannot.
        var pays = r.ChangeFor("cta", "table pays").Id;
        Check.Contains(Refused(() => r.Repo.Withdraw(pays)), "add method Pay", "Pay is in the way of its table");
        r.Repo.Withdraw(r.ChangeFor("cta", "method Refund").Id);
        Check.True(!File.ReadAllText(Path.Combine(r.Dir, "Billing.cs")).Contains("Refund", StringComparison.Ordinal) && File.ReadAllText(Path.Combine(r.Dir, "Till.cs")).Contains("Refund", StringComparison.Ordinal), "Refund goes alone");
        r.Repo.Undo();

        // A release of what was pulled does not bring it along, and says what is missing.
        r.Repo.Switch("/main");
        r.Feature("only");
        r.Repo.Pull("/cta", "Pay", null, null);
        Check.True(!File.Exists(Path.Combine(r.Dir, "Billing.cs")), "the file is not there");
        var trial = r.Repo.TrialRelease(new[] { "/only" });
        Check.True(!trial.Snapshot.Files.ContainsKey("Billing.cs") && trial.Warnings!.Count == 0, "a release goes without it: " + string.Join("; ", trial.Warnings!));
    }

    public static void ReadingCommitsDoesNotAskWhatWasDecided()
    {
        if (NoGit()) return;
        using var r = Shop();
        r.Repo.Deny("Pay", "Refund", "a parcel");
        r.Repo.Switch("/main");
        r.Feature("only");
        r.Feature("only/part");
        r.Write("part.txt", "one\n");
        r.Record("Part");
        r.Repo.Switch("/only");
        r.Repo.Pull("/cta", "Pay", null, null);
        // Merges after that do not bring it back: those cg makes, a release of others, and one made with git.
        r.Repo.Switch("/main");
        r.Write("Other.cs", "namespace S;\npublic class Other { }\n");
        r.Record("Other");
        r.Repo.ReleaseCreate("v1", new[] { "/main" });
        r.Repo.Rebase("/only", "v1");
        r.Repo.Switch("/only/part");
        r.Write("part.txt", "one\ntwo\n");
        r.Record("Part two");
        InOrder(r, "with decisions");
        foreach (var f in new[] { "only", "only/part" }) Check.True(!r.Repo.SnapshotOf(f).Files.ContainsKey("Billing.cs"), $"/{f} goes without it");
        Git(r.Dir, "switch", "-q", "-c", "own", "only");
        Git(r.Dir, "merge", "-q", "-m", "All", "cta", "only+part");
        r.Again();
        Check.True(r.Repo.SnapshotOf("own").Files.ContainsKey("Billing.cs"), "one that merges the other branch has it");

        using var bare = BareRemote();
        Git(r.Dir, "push", "-q", "--all", bare.Path);
        Git(r.Dir, "push", "-q", "--tags", bare.Path);
        var there = Repository.Init(bare.Path);
        Check.Equal(0, there.AllDecisions().Count, "it knows of no decision");
        // Which of two branches with the same commit was read first is all that differs.
        static string[] Bare(Repository x) => Everything(x).Select(l => System.Text.RegularExpressions.Regex.Replace(l, "\"origin\": \"[^\"]*\"", "")).ToArray();
        var (mine, theirs) = (Bare(r.Repo), Bare(there));
        Check.Equal(string.Join("\n", mine.Except(theirs)), string.Join("\n", theirs.Except(mine)), "and reads the same");
        there.Store.Close();
        Check.Equal("", string.Join("; ", Repository.Verify(bare.Path, false).Problems), "all in order there");
    }

    public static void ANoIsOpenAgainWhenItsCodeChanges()
    {
        if (NoGit()) return;
        using var r = Shop();
        r.Repo.Deny("Pay", "Refund", "a parcel");
        string? State() => r.Repo.Decisions().Single(d => d.Decision.Kind == DecisionKind.DoesNotNeed).State;
        Check.Equal(null, State(), "it holds");
        r.Write("Till.cs", TillCs.Replace("    {\n        return", "    {\n        // thanks\n        return"));
        Check.True(r.Record("A comment").Stale.All(s => !s.Contains("decided", StringComparison.Ordinal)) && State() == null, "another line says nothing about it");
        r.Edit("Billing.cs", "=> -id", "=> -id - 1");
        r.Record("Another body");
        Check.Equal(null, State(), "nor does another body of the other");
        var c = r.Repo.Store.GetFeature("cta").Changes.Select(r.Repo.Store.GetChange).Last(x => x.Summary.Contains("Pay", StringComparison.Ordinal));
        Check.True(c.Summary == "edit method Pay" && !Pulled(r.Repo.Pull("/cta", "Pay", null, "/main", true)).Contains("Refund", StringComparison.Ordinal), "it goes for the later edit as well");
        r.Edit("Till.cs", "int Pay(", "int Settle(");
        r.Record("Another name");
        Check.True(State() == null && !Pulled(r.Repo.Pull("/cta", "Settle", null, "/main", true)).Contains("Refund", StringComparison.Ordinal), "it holds under another name");
        r.Edit("Till.cs", "Settle(", "Pay(");
        r.Record("The old name");
        r.Edit("Till.cs", "order.Refund()", "order.Refund(1)");
        Check.Contains(string.Join("; ", r.Record("Another line").Stale), "decided that S.Till.Pay does not need S.Billing.Refund (a parcel); the code has changed", "the recording says so");
        Check.Contains(State() ?? "", "open again", "it is open again");
        Check.Contains(Pulled(r.Repo.Pull("/cta", "Pay", null, "/main", true)), "Refund", "and cg goes by its own judgement");
        var again = r.Repo.Deny("Pay", "Refund", "still");
        Check.Equal("a parcel", again.Replaced.Single().Reason, "the new one takes the place of the old one");
        r.Edit("Billing.cs", "Refund(int id)", "Refund(long id)");
        r.Record("Another parameter");
        Check.Contains(State() ?? "", "open again", "other parameters open it, too");
    }

    public static void WhatADeclarationLooksLikeFromOutside()
    {
        string Face(string kind, string name, string text) => Repository.FaceOf(new UnitState { Kind = kind, Name = name, Text = text });
        Check.Equal(Face("method", "A", "    /// <summary>x</summary>\n    [Fact]\n    public int A(int a,\n        List<string> b = null)\n    {\n        return 1;\n    }\n"), Face("method", "A", "  public int A(int a, List<string> b = null) { return 2; }\n"), "comments, attributes, line breaks and the body do not count");
        foreach (var (a, b) in new[]
        {
            ("public int A(int a) => 1;", "public int A(long a) => 1;"), ("public int A(int a) => 1;", "public long A(int a) => 1;"), ("def a(b, c):\n    pass", "def a(b, c, d):\n    pass"),
            ("def a(b, c=1):\n    pass", "def a(b, c=2):\n    pass"), ("public int Count { get; }", "public long Count { get; }"), ("func A(x int) (int, error) {", "func A(x int) error {"),
        }) Check.True(Face("m", "a", a) != Face("m", "a", b), a + " is not " + b);
        foreach (var (a, b) in new[] { ("def a(b):\n    pass", "def a(b):\n    return 1"), ("int x = 1;", "int x = 2;"), ("const f = (a) => a", "const f = (a) => a + 1"), ("create table x (\n a int\n);", "create table x (\n  a int\n);") })
            Check.Equal(Face("m", "a", a), Face("m", "a", b), a + " looks like " + b);
    }

    public static void BreaksCanBeAccepted()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("Link.cs", "namespace S;\npublic class Link\n{\n    public string Html() => \"a\";\n}\n"));
        r.Feature("lib");
        r.Edit("Link.cs", "Html()", "Html(string campaign)");
        r.Record("Campaigns");
        r.Repo.Switch("/main");
        r.Feature("use");
        r.Write("Banner.cs", "namespace S;\npublic class Banner\n{\n    public string Render(Link l) => l.Html();\n}\n");
        Check.Contains(string.Join("; ", r.Record("Banner").Clashes), "  [b", "a recording names what breaks");
        var b = r.Repo.FeatureCheck().Breaks.Single();
        Check.Contains(Refused(() => r.Repo.AcceptBreak("bnowhere", "x")), "finds no break", "one that is there");
        r.Repo.AcceptBreak(b.Id[..5], "never shipped together", "Ann");
        var report = r.Repo.FeatureCheck();
        Check.True(report.Breaks.Count == 0 && report.Accepted.Single().By.Author == "Ann", "it is accepted");
        Check.Contains(Refused(() => r.Repo.AcceptBreak(b.Id, "x")), "accepted already", "once is enough");
        Check.Contains(string.Join("; ", r.Repo.TrialRelease(new[] { "/lib", "/use" }).Warnings!), "1 more that somebody has accepted", "a release mentions it");
        r.Edit("Banner.cs", "l.Html();", "\"<b>\" + l.Html();");
        r.Record("Bold");
        report = r.Repo.FeatureCheck();
        Check.True(report.Accepted.Count == 0 && report.Breaks.Single().Was?.Reason == "never shipped together", "another line opens it again, and says what was decided");
        r.Repo.AcceptBreak(report.Breaks[0].Id, "still");
        Check.Equal(1, r.Repo.Decisions().Count, "the new decision takes its place");
        r.Repo.TakeBack(r.Repo.Decisions()[0].Decision.Id, "it ships after all");
        Check.True(r.Repo.FeatureCheck().Breaks.Single().Was == null, "taken back");
        InOrder(r, "with accepted breaks");
    }

    public static void DecisionsReachOthers()
    {
        if (NoGit()) return;
        using var ann = Shop();
        using var place = BareRemote();
        Git(ann.Dir, "push", "-q", "--follow-tags", place.Path, "main", "cta");
        using var folder = new TempFolder("cgbob-");
        Git(null, "clone", "-q", "-b", "cta", place.Path, folder.Path);
        using var bob = TempRepo.In(folder.Path);
        var server = Repository.Init(place.Path);

        var d = ann.Repo.Deny("Pay", "Refund", "a parcel", "Ann").Decision;
        ShareMarks(ann.Repo, server);
        Check.Contains(string.Join("; ", ShareMarks(bob.Repo, server)), "Ann decided: S.Till.Pay does not need S.Billing.Refund (a parcel)", "it is news");
        Check.Equal("", string.Join("; ", ShareMarks(bob.Repo, server)), "once");
        Check.True(!Pulled(bob.Repo.Pull("/cta", "Pay", null, "/main", true)).Contains("Refund", StringComparison.Ordinal), "and counts there");

        // Two who do not know of each other do not agree: the dependency stays until one of them says more.
        ann.Repo.TakeBack(d.Id, "not sure", "Ann");
        ShareMarks(ann.Repo, server);
        ShareMarks(bob.Repo, server);
        ann.Repo.Deny("Pay", "Refund", "a parcel", "Ann");
        var yes = bob.Repo.Require("Pay", "Refund", "through the bus", "Bob").Decision;
        foreach (var x in new[] { ann, bob, ann }) ShareMarks(x.Repo, server);
        foreach (var x in new[] { ann.Repo, bob.Repo })
        {
            var p = x.Pull("/cta", "Pay", null, "/main", true);
            Check.True(Pulled(p).Contains("Refund", StringComparison.Ordinal) && p.Disputed.Count == 1, "it comes along, and the pull says why: " + Pulled(p) + p.Disputed.Count + string.Join("; ", x.AllDecisions().Select(Json.Serialize)));
            Check.Equal(2, x.Decisions().Count(s => s.State != null), "both are shown as open");
        }
        Check.Equal(2, ann.Repo.Deny("Pay", "Refund", "Bob agrees", "Ann").Replaced.Count, "whoever knows of both settles it");
        foreach (var x in new[] { ann, bob }) ShareMarks(x.Repo, server);
        Check.Equal("Bob agrees", string.Join("; ", bob.Repo.Decisions().Select(s => s.Decision.Reason)), "for everyone");

        // Reverting the operation takes it back for everyone; undoing one that nobody knows of leaves nothing.
        ann.Repo.OpRevert(ann.Repo.Store.Operations().First(o => o.Command == "deps deny").Id);
        foreach (var x in new[] { ann, bob }) ShareMarks(x.Repo, server);
        Check.Equal(0, bob.Repo.Decisions().Count, "reverted");
        var before = ann.Repo.AllDecisions().Count;
        ann.Repo.Deny("Pay", "Refund", "a slip");
        ann.Repo.Undo();
        Check.Equal(before, ann.Repo.AllDecisions().Count, "undone");

        // Nobody can pass off something else as a decision.
        ann.Repo.Deny("Pay", "Refund", "for good", "Ann");
        foreach (var spoil in new Action<Decision>[] { x => x.Reason = "no", x => x.Author = "Bob", x => x.To = "../x", x => x.Replaces = [yes.Id] })
        {
            var marks = ann.Repo.Marks();
            spoil(marks.Decisions.Values.Single(d => d.Reason == "for good"));
            Check.Contains(Refused(() => Repository.ReadMarks(Json.Pack(marks))), "not marks", "a changed one is refused");
        }
        InOrder(ann, "who decides");
        InOrder(bob, "who is told");
        server.Store.Close();
        Check.Equal("", string.Join("; ", Repository.Verify(place.Path, false).Problems), "the server");
    }

    public static void ACommitCarriesWhatItsAuthorDecided()
    {
        if (NoGit()) return;
        using var ann = Shop();
        var d = ann.Repo.Deny("Pay", "Refund", "a parcel – nicht \"Geld\"").Decision;
        ann.Repo.Deny("Pay", "Refund", "Bob's", "Bob");
        ann.Write("a.txt", "a\n");
        ann.Repo.Record("A");
        var said = Git(ann.Dir, "log", "-1", "--format=%B");
        Check.True(said.Split("ChangeGraph-Decision: ").Length == 2 && said.Contains(d.Id, StringComparison.Ordinal), "only the author's own: " + said);
        ann.Write("a.txt", "b\n");
        ann.Repo.Record("B");
        Check.True(!Git(ann.Dir, "log", "-1", "--format=%B").Contains("ChangeGraph-Decision", StringComparison.Ordinal), "once");
        // Somebody writes one in another's name.
        Git(ann.Dir, "-c", "user.name=Mallory", "commit", "-q", "--allow-empty", "-m", "Hello\n\nChangeGraph-Decision: " + System.Text.Encoding.UTF8.GetString(Json.Pack(ann.Repo.AllDecisions().Last())));

        using var place = BareRemote();
        Git(ann.Dir, "push", "-q", "--follow-tags", place.Path, "main", "cta");
        using var folder = new TempFolder("cgbob-");
        Git(null, "clone", "-q", "-b", "cta", place.Path, folder.Path);
        using var bob = TempRepo.In(folder.Path);
        Check.Equal(d.Id, string.Join(" ", bob.Repo.AllDecisions().Select(x => x.Id)), "it arrives through any git server, and only that");
        Check.Equal("a parcel – nicht \"Geld\"", bob.Repo.AllDecisions()[0].Reason, "as it was written");
        InOrder(bob, "who hears of it");

        // Lost, and read again.
        var pack = Directory.GetFiles(Path.Combine(bob.Repo.Store.Dir, "packs"), "*.pack");
        bob.Repo.Store.Close();
        foreach (var file in pack)
        {
            List<Pack.Entry> rest;
            using (var p = new Pack(file)) rest = Enumerable.Range(0, p.Count).Where(i => p.Kind(i) != PackKind.Decision).Select(i => new Pack.Entry(p.Name(i).ToArray(), p.Kind(i), p.Raw(i), p.Plain(i), p.Sum(i).ToArray())).ToList();
            File.Delete(file);
            if (rest.Count > 0) Pack.Write(Path.GetDirectoryName(file)!, rest);
        }
        Check.Contains(string.Join("; ", Repository.Verify(folder.Path, false).Problems), "decision ", "verify misses it");
        Repository.Verify(folder.Path, true);
        Check.Equal("", string.Join("; ", Repository.Verify(folder.Path, false).Problems), "and repair gets it back");
        bob.Again();
        Check.Equal(1, bob.Repo.AllDecisions().Count, "from the commit");
    }

    public static void AFeatureThatBuildsOnAnotherGoesByDecisions()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("Shop.cs", "namespace S;\npublic class Shop\n{\n    public string Name() => \"shop\";\n}\n"));
        r.Feature("cta");
        r.Write("Parcel.cs", "public class Parcel\n{\n    public int Track() => 1;\n}\n");
        r.Write("rates.sql", "create table rates(id int);\n");
        r.Record("Parcels");
        r.Repo.Switch("/main");
        r.Feature("app");
        r.Write("App.cs", "namespace S;\npublic class App\n{\n    public int Run(dynamic music) => music.Track();\n}\n");
        Check.Contains(string.Join("; ", r.Record("App").Doubts), "may use method Parcel.Track of '/cta'", "a name alone is no link");
        Check.Equal("", AlongOf(r.Repo.TrialRelease(["/app"], "r0")), "and brings nothing along");
        r.Repo.Deny("App.Run", "Parcel.Track", "a song");
        Check.Equal("", string.Join("; ", r.Repo.TrialRelease(["/app"], "r0").Warnings!), "nobody asks again");
        Check.Contains(r.Repo.Require("Run", "rates.sql", "asks for it").Note ?? "", "'/cta' has rates.sql, and comes along when '/app' is released", "what is needed and elsewhere is said");
        Check.Equal("cta: S.App.Run>rates.sql", LinksOf(r.Repo, "app"), "and linked");
        Check.Equal("cta<app", AlongOf(r.Repo.TrialRelease(["/app"], "r0")), "it comes along");
        Check.Equal("", string.Join("; ", r.Repo.TrialRelease(["/app"], "r0").Warnings!), "and is not missed");
        InOrder(r, "after deciding");
    }
}
