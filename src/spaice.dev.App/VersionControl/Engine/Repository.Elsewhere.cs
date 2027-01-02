using System.Text;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Text;

namespace VersionControl.Engine;

// Work on a feature that was done in another folder than the repository's own.
public sealed partial class Repository
{
    /// <param name="Tip">The feature's last commit: with the work in it, or, when it clashes, the one it has to go on.</param>
    /// <param name="Recorded">What was recorded; null when the work clashes with what the feature got meanwhile.</param>
    /// <param name="Clashing">The files that both changed in one place.</param>
    /// <param name="Together">When it clashes, a commit with the files of both. The clashing ones have marks around the two versions, except those that are no text: they are as the work has them.</param>
    /// <param name="Made">The commit of the work as it was done, before anything was brought together with it.</param>
    public sealed record ElsewhereResult(string Tip, RecordResult? Recorded, List<string> Clashing, string? Together, string Made);

    /// <summary>
    /// Records work done in another folder in a feature, whatever feature this folder holds. When the feature has gone on
    /// since the work was begun, the two are brought together first, and it is recorded on top. When they clash, nothing is
    /// recorded.
    /// </summary>
    /// <param name="from">The feature's commit that the work was begun on.</param>
    /// <param name="tree">The git tree of all files with the work in them.</param>
    public ElsewhereResult RecordElsewhere(string feature, string from, string tree, string intent, string? author = null, string? about = null, string? task = null, string? by = null)
    {
        using var _ = Lock("record");
        feature = Existing(feature);
        if (task != null) task = TaskCalled(task);
        if (about?.Length > MostText) throw new CgException($"--about is longer than {MostText / 1024} KB");
        var f = Store.GetFeature(feature);
        if (f.Remote || f.Tip is not { } tip) throw new CgException($"/{feature} is not a branch here");
        if (!Store.KnowsCommit(from)) throw new CgException($"The commit {from[..Math.Min(9, from.Length)]} that the work was begun on is not known here any more");
        var shown = Git.WorkDir != null && Store.HasHead && Head == feature;
        if (shown && Git.Unfinished is { } what) throw Waiting(what);

        var (decisions, told) = ToTell(author ?? DefaultAuthor);
        var said = decisions.Length > 0 ? intent + "\n" + decisions : intent;
        var made = Git.WriteCommit(tree, new[] { from }, said, author ?? CommitAuthor, NextTime());
        var commit = made;
        if (tip != from)
        {
            var (both, clashing) = OnTop(feature, tip, from, made);
            if (clashing.Count > 0) return new ElsewhereResult(tip, null, clashing, Git.WriteCommit(both, new[] { tip }, said, author ?? CommitAuthor, NextTime()), made);
            commit = Git.WriteCommit(both, new[] { tip }, said, author ?? CommitAuthor, NextTime());
        }
        if (Git.Commit(commit).Tree == Git.Commit(tip).Tree) return new ElsewhereResult(tip, new RecordResult(new(), new(), new(), new(), null, new()), new(), null, made);
        // What somebody edits in the folder right now would take the new version of the same file back when it is recorded.
        if (shown && Edited() is { Count: > 0 } edited)
        {
            var (old, next, here) = (Git.FilesOf(tip), Git.FilesOf(commit), Git.FilesOnDisk(out List<string> _));
            // An edit that is just what this makes of the file is no edit any more afterwards.
            if (edited.Where(p => old.IdOf(p) != next.IdOf(p) && next.IdOf(p) != here.IdOf(p)).ToList() is { Count: > 0 } same)
                throw new CgException($"The folder has unrecorded edits in {string.Join(", ", same.Take(5))}{(same.Count > 5 ? $" and {same.Count - 5} more" : "")}, which this changes too. Record or discard them first.");
        }
        return Mutate("record", intent, () =>
        {
            var result = Recording(feature, tip, commit, told, (changes, _) =>
            {
                if (task != null || about != null) Describing(changes[^1].Group, about, task, by, author);
            }, here: false);
            return new ElsewhereResult(commit, result, new(), null, made);
        });
    }

    /// <summary>The files of a feature with the work of a commit that was begun on an earlier one of it, and the files where the two clash.</summary>
    private (string Tree, List<string> Clashing) OnTop(string feature, string tip, string from, string made)
    {
        // The work is read as changes only to see how it fits: it is recorded as others on top of the feature, so these are not kept.
        Store.Packs.Flush();
        var trial = new List<Change>();
        try
        {
            var began = StandsFor(from);
            var (changes, set) = Derive(began, Git.FilesOf(made), Git.Commit(made), feature, own: true);
            trial = changes;
            var (_, all) = BothOf(StandsFor(tip), (began.Base, set), Git.Split(tip, from), new List<string>());
            var snap = _materializer.Combine(all);
            var files = FilesOf(snap, new[] { tip, made });
            var (start, theirs, mine) = (Git.FilesOf(from), Git.FilesOf(tip), Git.FilesOf(made));
            var before = _materializer.Build(Whole(began));

            // A clash inside a method or the like is marked there.
            var clashing = snap.Conflicts.Select(c => c.Path).Where(p => p.Length > 0).ToHashSet(StringComparer.Ordinal);
            foreach (var path in clashing) files.Set(path, TextFile(Labelled(files[path], snap.Conflicts), theirs, mine, path));
            // What one of them removed and the other changed has no place left for marks: those files are compared line by line.
            var ops = trial.SelectMany(c => c.Ops).ToList();
            var removed = ops.Where(o => o.Kind is OpKind.UnitRemove or OpKind.FileRemove)
                .SelectMany(o => o.Kind == OpKind.FileRemove ? before.UnitsIn(o.Path!) : before.SelfAndDescendants(o.Unit)).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
            var meanwhile = Whole(StandsFor(tip)).Except(Whole(began)).Select(Store.GetChange).SelectMany(c => c.Ops).ToList();
            bool Edits(Op o) => o.Kind is OpKind.Edit or OpKind.Rename && !o.Placement;
            var gone = snap.Conflicts.Where(c => c.Path.Length == 0).Select(c => c.Unit).Concat(meanwhile.Where(o => Edits(o) && removed.Contains(o.Unit)).Select(o => o.Unit)).Distinct();
            foreach (var path in gone.Select(u => before.Units.GetValueOrDefault(u)?.Path).OfType<string>().Distinct().ToList())
            {
                if (theirs.IdOf(path) == start.IdOf(path) || mine.IdOf(path) == start.IdOf(path) || theirs.IdOf(path) == mine.IdOf(path)) continue;
                clashing.Add(path);
                if (!mine.ContainsKey(path)) files.Set(path, theirs.Get(path)!);
                else if (!theirs.ContainsKey(path)) files.Set(path, mine.Get(path)!);
                else files.Set(path, TextFile(Diff.Merge3(start.ContainsKey(path) ? start[path] : "", theirs[path], mine[path], NowLabel, WorkLabel).Text, theirs, mine, path));
            }
            // What both have made the same has nothing to put together: the same work recorded again adds nothing.
            foreach (var path in theirs.Keys.Union(mine.Keys).Where(p => theirs.IdOf(p) == mine.IdOf(p) && files.IdOf(p) != mine.IdOf(p)).ToList())
            {
                files.Set(path, mine.Get(path)!);
                clashing.Remove(path);
            }
            foreach (var path in clashing)
                if (mine.Get(path) is { } own && (NoText(theirs, path) || NoText(mine, path))) files.Set(path, own);
            var known = theirs.Entries.Concat(mine.Entries).Select(e => e.Value.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var (_, file) in files.Entries) if (file.Read != null && !known.Contains(file.Id)) Git.WriteBlob(file.Read());
            return (Git.WriteTree(files), clashing.Order(StringComparer.Ordinal).ToList());
        }
        finally
        {
            foreach (var c in trial) Store.ForgetChange(c.Id);
            Store.Packs.Forget();
        }

        static bool NoText(GitFiles files, string path) => files.ContainsKey(path) && VersionControl.Git.Whole.Is(files[path]);

        GitFile TextFile(string text, GitFiles theirs, GitFiles mine, string path)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return new GitFile(Git.WriteBlob(bytes), (theirs.Get(path) ?? mine.Get(path))?.Mode ?? GitFiles.Plain, () => bytes);
        }

        // Whoever settles it knows nothing of the ids of changes.
        static string Labelled(string text, List<ConflictInfo> conflicts)
        {
            foreach (var c in conflicts)
            {
                text = text.Replace(">>>>>>> " + Ids.Short(c.ChangeB), ">>>>>>> " + WorkLabel);
                text = text.Replace("<<<<<<< " + (c.ChangeA.Length > 0 ? Ids.Short(c.ChangeA) : "base"), "<<<<<<< " + NowLabel);
            }
            return text;
        }
    }

    /// <summary>What the marks around two clashing versions call them.</summary>
    private const string NowLabel = "in the feature now", WorkLabel = "this work";
}
