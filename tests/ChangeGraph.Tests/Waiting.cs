using VersionControl.Git;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>Merges that stop half way, and branches from before the first release: all of it without git.</summary>
public static partial class Tests
{
    /// <summary>A project where 'old' and 'clash' split off before the first release.</summary>
    private static TempFolder WithOldBranches()
    {
        var folder = new TempFolder("cgold-");
        var git = GitRepo.Init(folder.Path);
        string Commit(string? parent, string message, params (string, string)[] files)
        {
            var all = new GitFiles();
            foreach (var (path, text) in files) all.Set(path, new GitFile(git.WriteBlob(System.Text.Encoding.UTF8.GetBytes(text)), 0x81A4, null));
            return git.WriteCommit(git.WriteTree(all), parent == null ? [] : [parent], message, "Ada");
        }
        const string a = "namespace D;\n\npublic class A\n{\n    public int One() => 1;\n}\n";
        var start = Commit(null, "Start", ("A.cs", a), ("n.txt", "one\n"));
        var main = Commit(start, "Two", ("A.cs", a), ("n.txt", "two\n"), ("B.cs", "public class B { }\n"));
        var old = Commit(start, "Old work", ("A.cs", a.Replace("=> 1", "=> 11")), ("n.txt", "one\n"));
        var clash = Commit(old, "And this", ("A.cs", a.Replace("=> 1", "=> 11")), ("n.txt", "three\n"));
        git.Move([("main", null, main), ("old", null, old), ("clash", null, clash)], "test");
        git.Show("main", null, main, careful: false);
        return folder;
    }

    public static void BranchesFromBeforeTheStartBecomeFeatures()
    {
        using var folder = WithOldBranches();
        using var r = TempRepo.In(folder.Path, from: "main");
        Check.True(!r.Repo.Store.HasFeature("old"), "it starts too early");
        r.Write("n.txt", "edited\n");
        Check.Throws<CgException>(() => r.Repo.Adopt("old"), "unrecorded edits");
        r.Repo.Discard();
        Check.Throws<CgException>(() => r.Repo.Adopt("main"), "already");
        Check.Throws<CgException>(() => r.Repo.Adopt("none"), "no branch");

        Check.Equal(0, r.Repo.Adopt("old").Count, "no conflict");
        Check.Equal("old", r.Repo.Head, "it is a feature, and the current one");
        Check.Contains(r.Read("A.cs"), "=> 11", "with its own work");
        Check.Equal("two\n", r.Read("n.txt"), "and what the release has");
        Check.Equal(1, r.Repo.Store.GetFeature("old").Changes.Count, "its own work is its change");

        var before = r.Repo.Git.Branches()["clash"];
        Check.Equal("n.txt", string.Join(",", r.Repo.Adopt("clash")), "both changed this");
        r.Again();
        Check.Contains(r.Read("n.txt"), "<<<<<<<", "both are in the file");
        Check.Throws<CgException>(() => r.Repo.Record("Too early"), "n.txt");
        Check.Throws<CgException>(() => r.Repo.Switch("/main"), "not finished");
        r.Repo.Discard();
        Check.Equal("clash " + before, r.Repo.Git.HeadBranch + " " + r.Repo.Git.Branches()["clash"], "taken back");
        Check.Equal("three\n", r.Read("n.txt"), "with its files");
        Check.True(r.Repo.Git.Unfinished == null && r.Repo.DirtyFiles().Count == 0, "and nothing is left of it");

        r.Repo.Adopt("clash");
        r.Again();
        r.Write("n.txt", "two and three\n");
        Check.Equal("merge", r.Repo.Record("Settled").Finished, "finished by a recording");
        Check.Equal("clash", r.Repo.Head, "now it is a feature");
        Check.Equal(2, r.Repo.Git.Commit(r.Repo.Git.HeadCommit!).Parents.Count, "for git it is a merge");
        Check.Equal("two and three\n", r.Read("n.txt"), "with what was settled");
        r.Repo.Switch("/main");
        InOrder(r, "in the end");
        if (GitIsThere) { Git(r.Dir, "fsck", "--strict"); Check.Equal("", Git(r.Dir, "status", "--porcelain").Trim(), "git agrees"); }
    }

    /// <summary>What a merge leaves in .git while it waits, and that nothing of it stays: not even what older versions of cg wrote.</summary>
    public static void AWaitingMergeLeavesNoTraces()
    {
        using var folder = WithOldBranches();
        var git = GitRepo.Open(folder.Path);
        var (tip, other) = (git.HeadCommit!, git.Branches()["clash"]);
        string At(string name) => Path.Combine(folder.Path, ".git", name);
        string Traces() => string.Join(" ", MergeTraces.All.Where(t => File.Exists(At(t))));

        Check.Equal("n.txt", string.Join(",", git.Merge(other, "Together")), "both changed this");
        Check.Equal("MERGE_HEAD MERGE_MSG", Traces(), "as git leaves it");
        Check.Equal(other + "\n", File.ReadAllText(At("MERGE_HEAD")), "what is merged");
        Check.Throws<CgException>(() => git.Merge(other, "Again"), "one at a time");
        File.WriteAllText(At("lokad-integration"), "merge\n");
        git.TakeBack();
        Check.Equal(" two\n", Traces() + " " + File.ReadAllText(Path.Combine(folder.Path, "n.txt")), "taken back");
        Check.Equal(tip, git.HeadCommit, "to the same commit");

        git.Merge(other, "Together");
        File.WriteAllText(Path.Combine(folder.Path, "n.txt"), "two and three\n");
        Check.Equal($"{tip} {other}", string.Join(" ", git.Commit(git.Finish("Together", null)).Parents), "a merge of both");
        Check.Equal("", Traces(), "finished");
        Check.Equal(0, git.Merge(other, "Once more").Count, "nothing to do");
    }

    public static void WhatGitBeganCanBeFinishedOrTakenBack()
    {
        if (NoGit()) return;
        using var r = SomeWork();
        r.Repo.Switch("/a");
        r.Write("notes.txt", "one\nof a\n");
        r.Record("By a");
        r.Repo.Switch("/b");
        r.Write("notes.txt", "one\nof b\n");
        r.Record("By b");
        void Begin(params string[] how) { try { Git(r.Dir, how); } catch (Exception) { /* it stops at a conflict */ } r.Again(); }
        var (tip, files) = (r.Repo.Git.HeadCommit, r.Repo.ReadDisk().Entries.Count());

        foreach (var how in new[] { new[] { "merge", "a" }, ["cherry-pick", "a"], ["rebase", "a"] })
        {
            Begin(how);
            Check.Equal(how[0], r.Repo.Git.Unfinished, "it waits");
            Check.Throws<CgException>(() => r.Repo.Record("No"), "discard");
            r.Repo.Discard();
            Check.Equal($"b {tip} {files} ", $"{r.Repo.Git.HeadBranch} {r.Repo.Git.HeadCommit} {r.Repo.ReadDisk().Entries.Count()} {string.Join(",", r.Repo.DirtyFiles())}", how[0] + " is taken back");
            Check.Equal("", Git(r.Dir, "status", "--porcelain").Trim(), "git agrees");
            Check.True(!Git(r.Dir, "status").Contains("progress"), "and has nothing to finish either");
        }
        foreach (var how in new[] { "cherry-pick", "merge" })
        {
            Begin(how, "a");
            r.Write("notes.txt", $"one\nof both, after {how}\n");
            Check.Equal(how, r.Repo.Record("Both").Finished, "finished");
            Check.Equal(how == "merge" ? 2 : 1, r.Repo.Git.Commit(r.Repo.Git.HeadCommit!).Parents.Count, "with the right parents");
            Check.Equal($"one\nof both, after {how}\n", r.Read("notes.txt"), "as it was settled");
            Check.True(!Git(r.Dir, "status").Contains("progress") && Git(r.Dir, "status", "--porcelain").Trim() == "", "git agrees");
        }
        InOrder(r, "in the end");
    }

    public static void ALockThatIsJustBeingRemovedIsWaitedFor()
    {
        using var folder = new TempFolder("cglock-");
        var git = GitRepo.Init(folder.Path);
        var name = Path.Combine(folder.Path, ".git", "config.lock");
        File.WriteAllText(name, "");
        // Removed by one while another still has it open: on Windows the name stays until then, and opening it is denied.
        var open = new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (OperatingSystem.IsWindows()) new FileStream(name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.DeleteOnClose).Dispose();
        else File.Delete(name);
        // Longer than the lock itself is tried for.
        var gone = Task.Run(() => { Thread.Sleep(600); open.Dispose(); });
        git.Set("spaice", "was", "set");
        gone.Wait();
        Check.Contains(File.ReadAllText(Path.Combine(folder.Path, ".git", "config")), "was = \"set\"", "it waited, and then wrote");
        Check.True(!File.Exists(name), "and left no lock");
    }

    public static void FoldersOfOneRepositoryThatAreResetAtOnceTakeTurns()
    {
        using var folder = WithOldBranches();
        var commit = GitRepo.Open(folder.Path).Branches()["main"];
        var made = Enumerable.Range(0, 8).Select(i =>
        {
            var (dir, link) = (Path.Combine(folder.Path, "folders", "f" + i), Path.Combine(folder.Path, ".git", "worktrees", "f" + i));
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(link);
            File.WriteAllText(Path.Combine(link, "HEAD"), commit + "\n");
            File.WriteAllText(Path.Combine(link, "commondir"), "../..\n");
            File.WriteAllText(Path.Combine(link, "gitdir"), Path.Combine(dir, ".git").Replace('\\', '/') + "\n");
            File.WriteAllText(Path.Combine(dir, ".git"), "gitdir: " + link.Replace('\\', '/') + "\n");
            return dir;
        }).ToList();
        // Each takes the repository's config.lock for a moment, and removes it.
        Task.WaitAll(made.Select(dir => Task.Factory.StartNew(() =>
        {
            for (var round = 0; round < 25; round++) GitRepo.Open(dir).Discard(commit);
        }, TaskCreationOptions.LongRunning)).ToArray());
        foreach (var dir in made) Check.Equal("two\n", File.ReadAllText(Path.Combine(dir, "n.txt")), "with its files");
        Check.True(!File.Exists(Path.Combine(folder.Path, ".git", "config.lock")), "and no lock is left");
    }

    public static void AFolderThatMayNotBeWrittenToIsSaidAtOnce()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new TempFolder("cglock-");
        var git = GitRepo.Init(folder.Path);
        var dir = new DirectoryInfo(Path.Combine(folder.Path, ".git"));
        var rule = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        var rights = dir.GetAccessControl();
        rights.AddAccessRule(rule);
        dir.SetAccessControl(rights);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Check.Throws<UnauthorizedAccessException>(() => git.Set("spaice", "was", "set"), "config.lock");
            Check.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"no lock is waited for that isn't there, but it took {watch.Elapsed}");
        }
        finally
        {
            rights.RemoveAccessRule(rule);
            dir.SetAccessControl(rights);
        }
    }
}
