using VersionControl.Engine;
using VersionControl.Git;

namespace ChangeGraph.Tests;

/// <summary>What a program needs to bring the work of two people together by itself: to look before it does, and to do all of it or nothing.</summary>
public static partial class Tests
{
    public static void AJoinThatHasToBeCleanDoesAllOfItOrNothing()
    {
        using var ann = SomeWork();
        using var place = Bare();
        ann.Repo.Git.AddRemote("origin", place.Path);
        PushAll(ann);
        using var folder = new TempFolder("cgjoin-");
        var bob = ClonedFrom(place.Path, Path.Combine(folder.Path, "bob"));
        bob.Repo.Switch("/b");
        bob.Write("notes.txt", "one\nbob's\n");
        bob.Record("Bob's line");
        PushAll(bob);

        ann.Repo.Switch("/b");
        ann.Write("notes.txt", "one\nann's\n");
        ann.Record("Ann's line");
        Fetched(ann);
        var (_, tip, _) = ann.Repo.Behind("origin").Single(b => b.Feature.Name == "b");
        var (was, undo) = (ann.Repo.Store.GetFeature("b").Tip, ann.Repo.Store.OplogHead);
        var no = ann.Repo.Join("b", tip, "GitHub", clean: true)!;
        Check.Equal("notes.txt", string.Join(" ", no.Conflicts), "says where they do not fit");
        Check.Equal(was, ann.Repo.Store.GetFeature("b").Tip, "and the feature is as it was");
        Check.Equal(was, ann.Repo.Git.Branches()["b"], "its branch, too");
        Check.Equal(undo, ann.Repo.Store.OplogHead, "nothing to undo");
        Check.Equal("one\nann's\n", File.ReadAllText(Path.Combine(ann.Dir, "notes.txt")).Replace("\r\n", "\n"), "and the folder");

        var both = ann.Repo.Join("b", tip, "GitHub")!;
        Check.Equal("notes.txt", string.Join(" ", both.Conflicts), "without that, both are there between marks");
        Check.Contains(File.ReadAllText(Path.Combine(ann.Dir, "notes.txt")), "bob's", "his");
        Check.Contains(File.ReadAllText(Path.Combine(ann.Dir, "notes.txt")), "ann's", "and hers");
    }

    public static void SettlingAConflictSettlesAllOfItWhenOneSideEditedTwice()
    {
        using var ann = SomeWork();
        using var place = Bare();
        ann.Repo.Git.AddRemote("origin", place.Path);
        PushAll(ann);
        using var folder = new TempFolder("cgsettle-");
        var bob = ClonedFrom(place.Path, Path.Combine(folder.Path, "bob"));
        bob.Repo.Switch("/b");
        bob.Edit("Calc.cs", "checked(a + b);", "checked(b + a);");
        bob.Record("Bob's sum");
        PushAll(bob);
        ann.Repo.Switch("/b");
        ann.Edit("Calc.cs", "checked(a + b);", "checked(a + b + 0);");
        ann.Record("Ann's sum");
        ann.Edit("Calc.cs", "checked(a + b + 0);", "checked(a - -b);");
        ann.Record("Ann's sum again");
        Fetched(ann);
        ann.Repo.Join("b", ann.Repo.Behind("origin").Single(b => b.Feature.Name == "b").Tip, "GitHub");
        Check.True(ann.Repo.Status().Conflicts.Count > 0, "they changed the same");
        ann.Write("Calc.cs", GitFilesText(bob, "Calc.cs"));
        ann.Record("Bob's it is");
        Check.Equal(0, ann.Repo.Status().Conflicts.Count, "settled");
        Check.Equal(0, ann.Repo.TrialRelease(["/b"]).Release.Conflicts.Count, "so it can be released");
        Fetched(bob);
        PushAll(ann);
        Fetched(bob);
        bob.Repo.Join("b", bob.Repo.Behind("origin").Single(b => b.Feature.Name == "b").Tip, "GitHub");
        Check.Equal(0, bob.Repo.Status().Conflicts.Count, "for the other one as well");
    }

    private static string GitFilesText(TempRepo r, string path) => File.ReadAllText(Path.Combine(r.Dir, path));

    public static void APushOfSeveralNamesCanBeAllOrNothingAndForceOnlyWhatWasSeen()
    {
        using var r = SomeWork();
        using var place = Bare();
        var git = r.Repo.Git;
        git.AddRemote("origin", place.Path);
        git.Push("origin", [To(git, "main"), To(git, "b")], Plainly);
        var (a, b) = (git.Branches()["a"], git.Branches()["b"]);

        // b cannot go to a, so main's new neighbour does not go either.
        var moved = git.Push("origin", [("refs/heads/b", a), ("refs/heads/new", a)], Plainly, whole: true);
        Check.Equal(GitRepo.NotHere, moved.Single(m => m.Name == "b").No, "one is refused");
        Check.True(!GitRepo.Open(place.Path).Branches().ContainsKey("new"), "so the other is not there");
        git.Push("origin", [("refs/heads/b", a), ("refs/heads/new", a)], Plainly);
        Check.True(GitRepo.Open(place.Path).Branches().ContainsKey("new"), "one by one, it is");

        Check.Equal(GitRepo.NotHere, git.Push("origin", [("refs/heads/b", a)], Plainly, force: true, only: a).Single().No, "force, but it is at another commit than was seen");
        Check.Equal(b, GitRepo.Open(place.Path).Branches()["b"], "and stays there");
        Check.True(git.Push("origin", [("refs/heads/b", a)], Plainly, force: true, only: b).Single().No == null, "it is at the one that was seen");
        Check.Equal(a, GitRepo.Open(place.Path).Branches()["b"], "so it goes");
    }

    public static void AFetchLeavesOutTheBranchesItIsToldTo()
    {
        using var r = SomeWork();
        using var place = Bare();
        r.Repo.Git.AddRemote("origin", place.Path);
        PushAll(r);
        using var folder = new TempFolder("cgleave-");
        var git = GitRepo.Init(folder.Path);
        git.AddRemote("origin", place.Path);
        git.LeaveOut("origin", "b", true);
        git.LeaveOut("origin", "b", true);
        git.Fetch("origin", Plainly);
        Check.True(git.RemoteBranches().ContainsKey("origin/a") && !git.RemoteBranches().ContainsKey("origin/b"), "all but that one");
        Check.Contains(Git(folder.Path, "ls-remote", "--heads", "origin"), "refs/heads/b", "git can read the settings, too");
        Git(folder.Path, "fetch", "origin");
        Check.True(!GitRepo.Open(folder.Path).RemoteBranches().ContainsKey("origin/b"), "and leaves it out as well");
        git.LeaveOut("origin", "b", false);
        git.Fetch("origin", Plainly);
        Check.True(git.RemoteBranches().ContainsKey("origin/b"), "until it counts again");
    }

    public static void AReleaseIsTakenBackAndTheNextOneFollowsWhatItIsTold()
    {
        using var r = SomeWork();
        r.Repo.ReleaseCreate("v1", ["/a"]);
        var first = r.Repo.Store.GetRelease("v1").Commit;
        r.Repo.ReleaseCreate("v2", ["/b"], "v1");
        Check.Throws<VersionControl.Storage.CgException>(() => r.Repo.ReleaseDelete("v1"), "not when another one needs it");
        r.Repo.ReleaseDelete("v2");
        Check.True(!r.Repo.Store.HasRelease("v2") && !r.Repo.Git.TagIds().ContainsKey("v2"), "the release and its tag are gone");
        Check.Equal(first, r.Repo.Git.Branches()[Repository.LatestBranch], "the one before is the latest again");
        Check.True(r.Repo.Store.HasFeature("b"), "the feature stays");

        var start = r.Repo.Store.AllReleases().First().Name;
        r.Repo.ReleaseCreate("v2", ["/b"], start, after: [first]);
        var again = r.Repo.Store.GetRelease("v2").Commit;
        Check.True(r.Repo.Git.IsAncestor(first, again), "its commit follows the one that was named");
        Check.True(!r.Repo.Git.FilesOf(again).Keys.Contains("Use.cs") && r.Repo.Git.Commit(again).Parents.Count == 2, "without holding what that one has");
        Check.Equal("v2", Repository.ReleaseOf(r.Repo.Git.Commit(again)), "and it says which release it is");
        Check.Equal(null, Repository.ReleaseOf(r.Repo.Git.Commit(r.Repo.Git.Branches()["b"])), "which other commits do not");
        Check.Equal("", string.Join("; ", Repository.Verify(r.Dir, false).Problems), "all in order");
    }
}
