using System.Text;
using ChangeGraph.Storage;
using Lokad.Git;

namespace ChangeGraph.Git;

// A merge, rebase or the like that stopped half way: at a conflict here, or in an IDE or git.
public sealed partial class GitRepo
{
    private static readonly string[] Traces = ["MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD", "MERGE_MODE", "MERGE_MSG", "AUTO_MERGE", IntegrationState.FileName];

    private string Trace(string name) => Path.Combine(_repo.GitDirectory, name);

    /// <summary>A merge, rebase or the like that has begun and is not finished.</summary>
    public string? Unfinished
        => new[] { ("rebase-merge", "rebase"), ("rebase-apply", "rebase"), ("MERGE_HEAD", "merge"), ("CHERRY_PICK_HEAD", "cherry-pick"), ("REVERT_HEAD", "revert") }
            .FirstOrDefault(x => Path.Exists(Trace(x.Item1))).Item2;

    /// <summary>Whether it is one step that a commit completes, and not one of several.</summary>
    public bool OneStepLeft => Unfinished is { } what && what != "rebase" && !Directory.Exists(Trace("sequencer"));

    /// <summary>The files that both sides changed and that still have the marks of it.</summary>
    public List<string> Unresolved()
        => Guard(() => _repo.ReadIndex()).Where(e => e.Stage != GitIndexStage.Resolved).Select(e => e.Path.ToString()).Distinct().Where(path =>
        {
            var file = Path.Combine(WorkDir!, path);
            if (!File.Exists(file)) return false;
            var lines = File.ReadLines(file, Encoding.Latin1).ToList();
            return lines.Any(l => l.StartsWith("<<<<<<< ", StringComparison.Ordinal)) && lines.Any(l => l.StartsWith(">>>>>>> ", StringComparison.Ordinal));
        }).ToList();

    /// <summary>Merges a commit into the branch that is checked out, whose files must be as they were recorded.</summary>
    /// <returns>The files that both sides changed: the merge waits for them. None when it is done.</returns>
    public List<string> Merge(string commit, string message)
        => Guard(() => _repo.Merge(ObjectId.Parse(commit), Me, message: Encoding.UTF8.GetBytes(message + "\n"))).Conflicts.Select(c => c.Path.ToString()).Distinct().ToList();

    /// <summary>Commits what is in the folder as the end of a merge, cherry-pick or revert.</summary>
    public string Finish(string message, string? author)
    {
        var (branch, tip) = (HeadBranch!, HeadCommit!);
        var merged = File.Exists(Trace("MERGE_HEAD")) ? File.ReadAllLines(Trace("MERGE_HEAD")).Where(l => l.Length == 40 && !IsAncestor(l, tip)).ToList() : [];
        var tree = StageAll();
        var commit = merged.Count == 0 && tree == Commit(tip).Tree ? tip : WriteCommit(tree, merged.Prepend(tip).ToList(), message, author);
        Move([(branch, tip, commit)], "finish");
        Clear();
        return commit;
    }

    /// <summary>Puts branch and folder back to what they were before it began.</summary>
    public void TakeBack()
    {
        if (new[] { "MERGE_AUTOSTASH", "rebase-merge/autostash", "rebase-apply/autostash" }.Any(f => File.Exists(Trace(f))))
            throw new CgException("Edits were put aside when this began ('autostash'), and cg cannot bring them back: take it back with the program that began it");
        var rebase = new[] { "rebase-merge", "rebase-apply" }.Select(Trace).FirstOrDefault(Directory.Exists);
        string? branch = null;
        if (rebase != null)
        {
            var name = Path.Combine(rebase, "head-name");
            branch = File.Exists(name) && File.ReadAllText(name).Trim() is var n && n.StartsWith(Heads, StringComparison.Ordinal) && Branches().ContainsKey(n[Heads.Length..]) ? n[Heads.Length..]
                : throw new CgException("This rebase did not begin on a branch: take it back with the program that began it");
        }
        Clear();
        if (rebase != null) Directory.Delete(rebase, recursive: true);
        if (Directory.Exists(Trace("sequencer"))) Directory.Delete(Trace("sequencer"), recursive: true);
        var at = HeadCommit!;
        Discard(at);
        if (branch != null) Show(branch, at, Branches()[branch], careful: false);
    }

    private void Clear()
    {
        foreach (var name in Traces) File.Delete(Trace(name));
    }
}
