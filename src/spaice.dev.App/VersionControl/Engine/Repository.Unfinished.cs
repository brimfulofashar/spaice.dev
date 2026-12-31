using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

// Merges that wait for somebody, and branches that are no features yet.
public sealed partial class Repository
{
    private CgException Waiting(string what)
    {
        var open = Git.Unresolved();
        return new CgException($"A {what} is not finished" + (open.Count > 0 ? $"; both sides changed {string.Join(", ", open.Take(5))}{(open.Count > 5 ? ", ..." : "")}" : "") + ". " +
            (Git.OneStepLeft ? (open.Count > 0 ? "Edit that between the marks, then 'cg record -m <why>'" : "'cg record -m <why>' finishes it") + "; 'cg discard' takes it back"
                : "Finish it with the program that began it, or 'cg discard' takes it back" + (what == "rebase" ? "; 'cg feature rebase' moves a feature onto another release" : "")));
    }

    /// <summary>Records what is in the folder as the end of a merge.</summary>
    private RecordResult FinishMerge(string what, string message, string? author)
    {
        if (!Git.OneStepLeft || Git.HeadBranch is not { } branch || Git.Unresolved().Count > 0) throw Waiting(what);
        var before = Store.AllFeatures().FirstOrDefault(f => !f.Remote && f.Branch == branch)?.Changes.ToHashSet() ?? new();
        (_shown, _edited) = (Git.Finish(message, author ?? CommitAuthor), null);
        TakeIn();
        var now = Store.AllFeatures().FirstOrDefault(f => !f.Remote && f.Branch == branch);
        return new RecordResult(now?.Changes.Where(c => !before.Contains(c)).Select(Store.GetChange).ToList() ?? new(), new(), new(), new(), null, new()) { Finished = what };
    }

    /// <summary>
    /// Makes a feature of a branch that starts before the first release: it gets what the first release has, and what it
    /// has besides are the feature's changes. The branch is the one that is checked out afterwards.
    /// </summary>
    /// <returns>The files that both sides changed: then it waits for them to be edited and recorded.</returns>
    public List<string> Adopt(string branch)
    {
        using var _ = Lock("adopt");
        if (Git.WorkDir == null) throw new CgException("This repository has no working folder");
        EnsureClean();
        var (here, there) = (Git.Branches(), Git.RemoteBranches());
        if (!here.ContainsKey(branch) && !there.ContainsKey(branch) && there.Keys.Where(b => NameOfRemote(b) == branch).ToList() is [var only]) branch = only;
        var name = here.ContainsKey(branch) ? branch : there.ContainsKey(branch) ? NameOfRemote(branch) : throw new CgException($"There is no branch '{branch}'");
        if (name != branch && here.ContainsKey(name)) throw new CgException($"There is a branch '{name}' here already; adopt that one");
        var tip = here.GetValueOrDefault(branch) ?? there[branch];
        if (IsSinceRoot(tip)) throw new CgException($"'{branch}' starts after the first release: it is a feature already");
        var first = Store.AllReleases().First(r => r.On == null);
        if (Git.Split(Root, tip) == null) throw new CgException($"'{branch}' has no history in common with {first.Name}");
        var (was, at) = (Git.HeadBranch, Git.HeadCommit);
        if (name != branch) Git.Move([(name, null, tip)], "adopt");
        Git.Show(name, at, tip, careful: false);
        List<string> open;
        try { open = Git.Merge(Root, $"Merge {first.Name} into {name}"); }
        catch (CgException) when (was != null && Git.Unfinished == null)
        {
            Git.Show(was, tip, at!, careful: false);
            throw;
        }
        (_shown, _edited) = (Git.HeadCommit, null);
        if (open.Count == 0) TakeIn();
        return open;
    }
}
