using VersionControl.Engine;
using VersionControl.Model;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>Releases that take a feature up to one of its recordings, while its branch goes on.</summary>
public static partial class Tests
{
    private static string TwoCs(string methods, string a = "1") => "namespace Shop;\n\npublic class Two\n{\n" + string.Concat(methods.Select(m => $"    public int {m}()\n    {{\n        return {(m == 'A' ? a : "1")};\n    }}\n\n")) + "}\n";
    private static string OneCs(string uses) => $"namespace Shop;\n\npublic class One\n{{\n    public int Go()\n    {{\n        return {uses};\n    }}\n}}\n";

    /// <summary>/One uses /Two, which has A, B and C in r1, and D, E and F since.</summary>
    private static (TempRepo Repo, Dictionary<string, string> At) TwoGoesOn()
    {
        var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        var at = new Dictionary<string, string>();
        foreach (var m in new[] { "A", "AB", "ABC" }) at[m[^1..]] = Work(r, "Two", "Two.cs", TwoCs(m)).Changes[0].Group;
        at["one"] = Work(r, "One", "One.cs", OneCs("new Two().A()")).Changes[0].Group;
        Work(r, "Three", "Three.cs", "namespace Shop;\n\npublic class Three { }\n");
        r.Repo.ReleaseCreate("r1", ["/One", "/Three"], "r0");
        foreach (var m in new[] { "ABCD", "ABCDE", "ABCDEF" }) at[m[^1..]] = Work(r, "Two", "Two.cs", TwoCs(m)).Changes[0].Group;
        at["one again"] = Work(r, "One", "One.cs", OneCs("new Two().A() + 1")).Changes[0].Group;
        return (r, at);
    }

    public static void AFeatureStopsAtARecording()
    {
        var (r, at) = TwoGoesOn();
        using var _ = r;
        Check.Equal("One 1", AddedBy(r.Repo.TrialRelease(["/One"], "r1")), "what r1 has of /Two stays, although that went on");
        var free = r.Repo.TrialRelease(["/One"], "r0");
        Check.Contains(free.Snapshot.Render("Two.cs"), "F()", "fresh: /Two comes along as it is now");

        var pinned = r.Repo.ReleaseCreate("fresh", ["/One", "/Two@" + at["C"]], "r0");
        Check.Equal(TwoCs("ABC"), Git_Text(r, "fresh", "Two.cs"), "up to the third one");
        Check.Equal("", AlongOf(pinned) + Told(pinned).Replace("  ", ""), "and nothing more of it, and nothing missing");
        Check.Equal($"Two {at["C"]} 3", string.Join(" ", pinned.Pinned.Select(p => $"{p.Feature} {p.UpTo} {p.Later}")), "it says so");
        Check.Equal(at["C"], r.Repo.Store.GetRelease("fresh").Features["Two"].UpTo, "and keeps it");
        Check.Equal(TwoCs("ABCDEF"), r.Repo.SnapshotOf("Two").Render("Two.cs"), "the branch has all of its work");

        // The one that needs it stops, too: what it needed then is enough.
        var both = r.Repo.TrialRelease(["/One@" + at["one"], "/Two@" + at["A"]], "r0");
        Check.Equal("One 4; Two 4", AddedBy(both), "both up to the first");
        Check.Equal("", Told(both), "which fit");
        Check.Equal(OneCs("new Two().A()"), both.Snapshot.Render("One.cs"), "as it was");
        // An id of a change does as well, and so does a prefix.
        Check.Equal(AddedBy(both), AddedBy(r.Repo.TrialRelease(["/One@" + at["one"][..9], "/Two@" + r.Repo.Store.GetFeature("Two").Changes.First(c => r.Repo.Store.GetChange(c).Group == at["A"])], "r0")), "by a change");
        SameForOthers(r);
    }

    public static void WhatHasMoreSinceIsTold()
    {
        var (r, at) = TwoGoesOn();
        using var _ = r;
        string Behind(string[] features, string on = "r1", string[]? changes = null) => string.Join("; ", r.Repo.TrialRelease(features, on, changes).Behind);
        Check.Equal($"/Two is still at {at["C"][..9]} \"Two\": 3 later recording(s) are not in it", Behind(["/One"]), "r1 has /Two up to the third");
        Check.Equal("", Behind(["/One", "/Two"]), "not when it is chosen");
        Check.Equal("", Behind(["/One", "/Two@" + at["D"]]), "nor when it is to stop: that is said with it");
        Check.Equal("2 recording(s) of /Two are not in it", Behind(["/One"], changes: [at["F"]]), "some in between");
        Check.Contains(Behind(["/Three"]), "/One is still at", "any feature that has more");

        r.Repo.ReleaseCreate("r2", ["/One", "/Two@" + at["D"]], "r1");
        Check.Contains(Behind(["/One"], "r2"), $"/Two is still at {at["D"][..9]}", "the next one is told where it stopped");
        Check.Equal("", Behind(["/One"], "r1"), "a hotfix for an older one is not");
        r.Repo.ReleaseCreate("r3", ["/Two"], "r2");
        Check.Equal(TwoCs("ABCDEF"), Git_Text(r, "r3", "Two.cs"), "chosen without a recording: all of it");

        // Work that another feature has pulled is not its own.
        r.Repo.FeatureNew("/Four", "r0");
        r.Repo.Switch("/Four");
        r.Repo.Pull("/Two", null, [r.Repo.Store.GetFeature("Two").Changes.First(c => r.Repo.Store.GetChange(c).Group == at["A"])], null, false);
        Work(r, "Four", "Four.cs", "namespace Shop;\n\npublic class Four { }\n");
        Check.Equal("", Behind(["/One"], "r3"), "/Four has never been in a release");
    }

    public static void WhatWaitsAtTheRemoteIsTold()
    {
        var (ann, at) = TwoGoesOn();
        using var _ = ann;
        using var place = Bare();
        ann.Repo.Git.AddRemote("origin", place.Path);
        PushAll(ann);
        using var folder = new TempFolder("cgwait-");
        using var bob = ClonedFrom(place.Path, folder.Path);
        bob.Repo.Switch("/Two");
        foreach (var m in new[] { "ABCDEFG", "ABCDEFGH" }) { bob.Write("Two.cs", TwoCs(m)); bob.Record("By Bob"); }
        PushAll(bob);

        string Waiting(string[] features, string on = "r0", string[]? changes = null) => string.Join("; ", ann.Repo.TrialRelease(features, on, changes).Waiting.Select(w => $"{w.Feature} {w.Remote} {w.Commits}"));
        Check.Equal("", Waiting(["/Two"]), "nobody has looked");
        Fetched(ann);
        Check.Equal("Two origin 2", Waiting(["/Two"]), "of a feature that is chosen");
        Check.Contains(Told(ann.Repo.TrialRelease(["/One"], "r0")), "/Two: origin has 2 commit(s) that are not in yours, so they are not in this release; 'cg fetch --merge --all' brings them in", "or that comes along");
        Check.Equal("", Waiting(["/Three"]), "not of one that is not in it");
        Check.Equal("", Waiting(["/One", "/Two@" + at["C"]]), "nor of one that is to stop earlier");
        Check.Equal("", Waiting([], "r1", [at["D"]]), "nor of single recordings");
        ann.Repo.FeatureNew("/Two/Part");
        Work(ann, "Two/Part", "Part.cs", "namespace Shop;\n\npublic class Part { }\n");
        Check.Equal("Two origin 2", Waiting(["/Two/Part"]), "but of what a nested one sits in");

        var (f, tip, commits) = ann.Repo.Behind("origin").Single();
        ann.Repo.Join(f.Name, tip, "origin");
        Check.Equal("", Waiting(["/Two"]), "and no more once it is in");
        Check.Contains(ann.Repo.TrialRelease(["/Two"], "r0").Snapshot.Render("Two.cs"), "H()", "with the work of both");
    }

    public static void APinHoldsWhateverIsNeeded()
    {
        var (r, at) = TwoGoesOn();
        using var _ = r;
        Work(r, "One", "One.cs", OneCs("new Two().D()"));
        Check.Equal("Two<One", AlongOf(r.Repo.TrialRelease(["/One"], "r1")), "without a pin, all of /Two comes along");
        var early = r.Repo.TrialRelease(["/One", "/Two@" + at["C"]], "r1");
        Check.True(!early.Snapshot.Render("Two.cs").Contains("D()", StringComparison.Ordinal), "with one it does not");
        Check.Contains(Told(early), $"'/One' needs Shop.Two.D, which is not in it: '/Two' stops at {at["C"][..9]}, and would have to go on to {at["D"][..9]}", "it says what is missing, and where to stop");
        var enough = r.Repo.TrialRelease(["/One", "/Two@" + at["D"]], "r1");
        Check.Equal("One 2; Two 1", AddedBy(enough).Replace("One 1+1", "One 2"), "there it is enough");
        Check.Equal("", Told(enough), "nothing is missing");

        // Older than what the release underneath has: that is not taken back.
        var back = r.Repo.TrialRelease(["/One", "/Two@" + at["A"]], "r1");
        Check.Contains(Told(back), "r1 has '/Two' further than", "said");
        Check.Contains(back.Snapshot.Render("Two.cs"), "C()", "and still there");

        // A newer version of something that it has.
        Work(r, "Two", "Two.cs", TwoCs("ABCDEF", "2"));
        Work(r, "One", "One.cs", OneCs("new Two().A() + 2"));
        Check.Contains(Told(r.Repo.TrialRelease(["/One", "/Two@" + at["F"]], "r1")), "'/One' was written for a newer Shop.Two.A", "older code than it was written for");

        // Naming one recording of a feature that is needed as a whole.
        Check.Contains(Told(r.Repo.TrialRelease(["/One"], "r0", [at["F"]])), "all of '/Two' comes along, and not only what you named", "no silence about that");
        Check.Throws<CgException>(() => r.Repo.TrialRelease(["/Two@" + at["C"]], "r1", [at["D"]]), "later than the pin");
        Check.Throws<CgException>(() => r.Repo.TrialRelease(["/Two", "/Two@" + at["C"]], "r1"), "both");
        Check.Throws<CgException>(() => r.Repo.TrialRelease(["/Three@" + at["C"]], "r1"), "of another feature");
    }

    public static void APinAndNestedOrPulledOrWithdrawnWork()
    {
        var (r, at) = TwoGoesOn();
        using var _ = r;
        // Nested: the branch of a sub-feature has its parent's code as it was when that was last taken over.
        r.Repo.FeatureNew("/Two/Part");
        var first = Work(r, "Two/Part", "Part.cs", "namespace Shop;\n\npublic class Part { }\n").Changes[0].Group;
        Work(r, "Two/Part", "Part.cs", "namespace Shop;\n\npublic class Part { public int N; }\n");
        Work(r, "Two", "Two.cs", TwoCs("ABCDEFG"));
        var part = r.Repo.ReleaseCreate("part", ["/Two/Part@" + first], "r0");
        Check.Equal(TwoCs("ABCDEF"), Git_Text(r, "part", "Two.cs"), "what /Two had then");
        Check.Equal("namespace Shop;\n\npublic class Part { }\n", Git_Text(r, "part", "Part.cs"), "and the part, as it was");
        Check.Throws<CgException>(() => r.Repo.TrialRelease(["/Two/Part", "/Two@" + at["C"]], "r0"), "what a chosen one sits in cannot stop earlier");

        // Another feature builds on what came after.
        r.Repo.FeatureNew("/Four", "r0");
        r.Repo.Switch("/Four");
        r.Repo.Pull("/Two", null, [r.Repo.Store.GetFeature("Two").Changes.First(c => r.Repo.Store.GetChange(c).Group == at["F"])], null, false);
        r.Write("Two.cs", r.Read("Two.cs").Replace("F()", "Last()"));
        r.Record("rename");
        Check.Equal("", string.Join(" ", r.Repo.TrialRelease(["/Four", "/Two@" + at["C"]], "r0").Release.Conflicts.Select(c => c.Name)), "it has that itself");

        // What has been withdrawn since was in it then.
        r.Repo.Switch("/Two");
        var b = r.Repo.Store.GetFeature("Two").Changes.First(c => r.Repo.Store.GetChange(c).Group == at["B"]);
        r.Repo.Withdraw(b);
        Check.Contains(Told(r.Repo.TrialRelease(["/Two@" + at["C"]], "r0")), "which has been withdrawn since", "told");
        Check.Throws<CgException>(() => r.Repo.TrialRelease(["/Two@" + at["B"]], "r0"), "and nothing stops at that");
        SameForOthers(r);
    }
}
