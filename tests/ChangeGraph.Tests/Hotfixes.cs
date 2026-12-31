using VersionControl.Engine;
using VersionControl.Model;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>A fix in a feature that has gone on since: out for an older release, and then into the next one.</summary>
public static partial class Tests
{
    private static string PayCs(string fee, string more = "") => $"namespace Shop;\n\npublic class Pay\n{{\n    public decimal Fee(decimal a)\n    {{\n        return {fee};\n    }}\n{more}}}\n";
    private const string Refund = "\n    public decimal Refund(decimal a)\n    {\n        return -a;\n    }\n";
    private const string HalfDone = "\n    public decimal Unfinished()\n    {\n        return 0;\n    }\n";

    /// <summary>r1 has /Pay, r2 more of it, r3 something else. Then the fee is fixed in /Pay, which has unfinished work as well.</summary>
    private static (TempRepo Repo, string Fix) FixedAfterThreeReleases()
    {
        var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        Work(r, "CTA", "Cta.cs", "namespace Shop;\n\npublic class Cta { }\n");
        Work(r, "Pay", "Pay.cs", PayCs("a * 2"));
        r.Repo.ReleaseCreate("r1", ["/CTA", "/Pay"], "r0");
        Work(r, "Pay", "Pay.cs", PayCs("a * 2", Refund));
        r.Repo.ReleaseCreate("r2", ["/Pay"], "r1");
        Work(r, "Search", "Search.cs", "namespace Shop;\n\npublic class Search { }\n");
        r.Repo.ReleaseCreate("r3", ["/Search"], "r2");
        Work(r, "Pay", "Pay.cs", PayCs("a * 2", Refund + HalfDone));
        var fix = Work(r, "Pay", "Pay.cs", PayCs("a / 50", Refund + HalfDone)).Changes[0].Group;
        Work(r, "Next", "Next.cs", "namespace Shop;\n\npublic class Next { }\n");
        return (r, fix);
    }

    private static string AddedBy(ReleaseReport r) => string.Join("; ", r.Added.Select(a => $"{(a.From != null ? a.From + ":" : "")}{a.Feature} {string.Join("+", a.Recordings.Select(x => x.Changes + (x.Needed ? "!" : "")))}"));

    public static void AHotfixTakesOnlyTheFix()
    {
        var (r, fix) = FixedAfterThreeReleases();
        using var _ = r;
        Check.Equal("Pay 1+1+1", AddedBy(r.Repo.TrialRelease(["/Pay"], "r1")), "the whole feature would bring three recordings");
        var hot = r.Repo.ReleaseCreate("r1.1", [], "r1", changes: [fix]);
        Check.Equal("Pay 1", AddedBy(hot), "only the fix");
        Check.Equal(PayCs("a / 50"), Git_Text(r, "r1.1", "Pay.cs"), "the file of r1 with the fix, and nothing of what came later");
        Check.Equal("Cta Page Pay", FilesIn(r.Repo, "r1.1"), "like r1");
        Check.Equal("r3", r.Repo.LatestRelease(), "the latest stays");
        Check.Throws<CgException>(() => r.Repo.TrialRelease([], "r1.1", [fix]), "already");

        var next = r.Repo.TrialRelease(["/Next"], "r3");
        Check.Contains(Told(next), "r1.1 was made on r1 and has part of /Pay, which this release does not: --with r1.1 adds it", "the next one is told");
        Check.Equal("r1.1", string.Join(" ", next.LeftOut.Select(l => l.Release)), "by name");
        var r4 = r.Repo.ReleaseCreate("r4", ["/Next"], "r3", with: ["r1.1"]);
        Check.Equal("Next 3; r1.1:Pay 1", AddedBy(r4), "what r1.1 adds to r1, and /Next");
        Check.Equal(PayCs("a / 50", Refund), Git_Text(r, "r4", "Pay.cs"), "the fix, what r2 brought, and not the unfinished work");
        Check.Equal("Cta Next Page Pay Search", FilesIn(r.Repo, "r4"), "all that r3 has");
        Check.Equal("r3 r1.1", string.Join(" ", r.Repo.Git.Commit(r.Repo.Store.GetRelease("r4").Commit).Parents.Select(p => r.Repo.Store.AllReleases().First(x => x.Commit == p).Name)), "git sees where it comes from");
        Check.Equal("", string.Join(" ", r.Repo.TrialRelease(["/Pay"], "r4").LeftOut.Select(l => l.Release)), "nothing is missing any more");
        Check.Contains(Told(r.Repo.TrialRelease(["/Pay"], "r4", with: ["r1.1"])), "r4 has all that r1.1 adds", "taking it again is no harm");
        Check.Throws<CgException>(() => r.Repo.TrialRelease(["/Pay"], "r4", with: ["r3"]), "built on r3");
        SameForOthers(r);
    }

    public static void AMissingHotfixIsToldUntilItIsIn()
    {
        var (r, fix) = FixedAfterThreeReleases();
        using var _ = r;
        r.Repo.ReleaseCreate("r1.1", [], "r1", changes: [fix]);
        r.Repo.ReleaseCreate("r4", ["/Next"], "r3");
        Check.Equal("r1.1", string.Join(" ", r.Repo.TrialRelease(["/Next"], "r1").LeftOut.Select(l => l.Release)), "another one for r1 is told of the first");
        r.Repo.ReleaseCreate("side", ["/Next"], "r3");
        Check.Equal("r1.1", string.Join(" ", r.Repo.TrialRelease(["/Next"], "r1").LeftOut.Select(l => l.Release)), "but not of what stands on a later one");
        Check.Equal("r1.1", string.Join(" ", r.Repo.TrialRelease(["/Next"], "r2").LeftOut.Select(l => l.Release)), "and one for r2 as well");
        Work(r, "More", "More.cs", "namespace Shop;\n\npublic class More { }\n");
        Check.Equal("r1.1", string.Join(" ", r.Repo.TrialRelease(["/More"], "r4").LeftOut.Select(l => l.Release)), "r4 left it out, r5 is told as well");

        // A second hotfix stands on the first one: it is told once, and brings both.
        var second = Work(r, "CTA", "Cta.cs", "namespace Shop;\n\npublic class Cta { public int Clicks; }\n").Changes[0].Group;
        r.Repo.ReleaseCreate("r1.2", [], "r1.1", changes: [second]);
        Check.Equal("r1.2", string.Join(" ", r.Repo.TrialRelease(["/More"], "r4").LeftOut.Select(l => l.Release)), "the last of them");
        Check.Equal("More 3; r1.2:CTA 1; r1.2:Pay 1", AddedBy(r.Repo.TrialRelease(["/More"], "r4", with: ["r1.2"])), "both fixes");

        // What /Pay got instead makes the fix unneeded; somebody has to say so.
        var other = Work(r, "Pay", "Pay.cs", PayCs("a / 40", Refund + HalfDone)).Changes[0].Id;
        r.Repo.Supersede(r.Repo.Store.GetRelease("r1.1").ChangeSet.Except(r.Repo.Store.GetRelease("r1").ChangeSet).Single(), other, "right rate");
        r.Repo.ReleaseCreate("r5", ["/Pay", "/CTA", "/More"], "r4");
        Check.Equal("", string.Join(" ", r.Repo.TrialRelease(["/Pay"], "r5").LeftOut.Select(l => l.Release)), "nothing is left out");
        SameForOthers(r);
    }

    public static void AFixBringsOnlyWhatItBuildsOn()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        Work(r, "Rates", "Rates.cs", "namespace Shop;\n\npublic class Rates\n{\n    public static decimal Low() => 1;\n}\n");
        Work(r, "Pay", "Pay.cs", PayCs("a * 2"));
        r.Repo.ReleaseCreate("r1", ["/Pay"], "r0");
        Work(r, "Pay", "Pay.cs", PayCs("a * 2", Refund));
        Work(r, "Pay", "Pay.cs", PayCs("a * 3", Refund));                       // another change of the same method, before the fix
        var fix = Work(r, "Pay", "Pay.cs", PayCs("a * 3 * Rates.Low()", Refund)).Changes[0].Group;
        var hot = r.Repo.ReleaseCreate("r1.1", [], "r1", changes: [fix]);
        Check.Equal("Pay 1!+1; Rates 4", AddedBy(hot), "the edit underneath and the feature it uses, not Refund");
        Check.Equal("Rates<Pay", AlongOf(hot), "why");
        Check.Equal("Page Pay Rates", FilesIn(r.Repo, "r1.1"), "the files");
        Check.True(!Git_Text(r, "r1.1", "Pay.cs").Contains("Refund", StringComparison.Ordinal), "without the rest of /Pay");
        SameForOthers(r);

        // A fix that calls something new of the same feature.
        Work(r, "Pay", "Pay.cs", PayCs("a * 3 * Rates.Low()", Refund + "\n    private decimal Round(decimal a)\n    {\n        return decimal.Round(a, 2);\n    }\n"));
        var uses = Work(r, "Pay", "Pay.cs", PayCs("Round(a * 3)", Refund + "\n    private decimal Round(decimal a)\n    {\n        return decimal.Round(a, 2);\n    }\n")).Changes[0].Group;
        Check.Equal("Pay 1!+1", AddedBy(r.Repo.TrialRelease([], "r1.1", [uses])), "comes along as well");
        // Of a sub-feature, only the change.
        r.Repo.FeatureNew("/Pay/Card");
        var part = Work(r, "Pay/Card", "Card.cs", "namespace Shop;\n\npublic class Card { }\n").Changes[0].Group;
        Check.Equal("Pay/Card 3", AddedBy(r.Repo.TrialRelease([], "r1.1", [part])), "without the feature it sits in");
        r.Repo.ReleaseCreate("r1.2", [], "r1.1", changes: [uses, part]);
        SameForOthers(r);
    }

    public static void AHotfixThatMeetsAnotherChangeIsAConflict()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        Work(r, "Pay", "Pay.cs", PayCs("a * 2"));
        r.Repo.ReleaseCreate("r1", ["/Pay"], "r0");
        var fix = Work(r, "Pay", "Pay.cs", PayCs("a / 50")).Changes[0].Group;
        r.Repo.ReleaseCreate("r1.1", [], "r1", changes: [fix]);
        Work(r, "Vat", "Pay.cs", PayCs("a * 2 * 1.05m"), "r1");
        r.Repo.ReleaseCreate("r2", ["/Vat"], "r1");
        var trial = r.Repo.TrialRelease([], "r2", with: ["r1.1"]);
        Check.Equal(1, trial.Release.Conflicts.Count, "both changed the fee");
        Check.Throws<CgException>(() => r.Repo.ReleaseCreate("r3", [], "r2", with: ["r1.1"]), "conflict");
        r.Repo.Switch("/Vat");
        r.Repo.Pull("/Pay", null, [r.Repo.Store.GetRelease("r1.1").ChangeSet.Except(r.Repo.Store.GetRelease("r1").ChangeSet).Single()], null, false);
        r.Write("Pay.cs", PayCs("a / 50 * 1.05m"));
        r.Record("both");
        var r3 = r.Repo.ReleaseCreate("r3", ["/Vat"], "r2", with: ["r1.1"]);
        Check.Equal(PayCs("a / 50 * 1.05m"), Git_Text(r, "r3", "Pay.cs"), "as it was settled in /Vat");
        SameForOthers(r);
    }
}
