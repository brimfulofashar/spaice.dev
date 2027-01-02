using System.Security.Cryptography;
using System.Text;
using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Resolve;
using VersionControl.Storage;
using VersionControl.Text;

namespace spaice.dev.App.Base;

/// <summary>What is recorded in a feature, in a folder of its own to be checked there.</summary>
public sealed partial class Solution
{
    /// <summary>What ChangeGraph keeps in a folder it writes a feature to: the files that are from it.</summary>
    private const string WrittenList = ".cg-export";

    /// <summary>
    /// Puts what is recorded in a feature into a folder like those of tasks (see <see cref="TaskFolder"/>), made when it isn't
    /// there. Only files that differ are written, and what builds left there that git ignores stays, so the next build
    /// has little to do. Returns the feature's newest commit, and what couldn't be put together, since two changed it:
    /// the folder isn't touched then.
    /// </summary>
    /// <param name="parts">Where to put the feature together with those it uses, on the way; null when it uses none.</param>
    /// <param name="work">A task's folder in the feature, whose edits aren't recorded yet and are to be in it too.</param>
    public (string Tip, List<string> Clashes) PutRecorded(string folder, string feature, string? parts, TaskFolder? work = null)
    {
        var tip = TipOf(feature);
        var (commit, clashes) = parts is null ? (tip, []) : Change(r => WithUses(r, feature, tip, parts));
        if (clashes.Count == 0 && work is not null)
        {
            var tree = work.Stage();
            (commit, clashes) = Change(r => WithWork(r, commit, work.Commit, tree));
        }
        if (clashes.Count > 0) return (tip, clashes);
        Put(folder, commit, []);
        return (tip, []);
    }

    /// <summary>A commit, on no branch, with the files of another and a task's work: line by line where both changed a file since the work was begun.</summary>
    /// <param name="from">The commit the work was begun on.</param>
    /// <param name="tree">All files with the work in them.</param>
    private static (string Commit, List<string> Clashes) WithWork(Repository r, string on, string from, string tree)
    {
        const string about = "A task's work, to be tested before it is recorded";
        var made = r.Git.WriteCommit(tree, [from], about, r.Git.Commit(from));
        if (on == from) return (made, []);
        var (was, now, files) = (r.Git.FilesOf(from), r.Git.FilesOf(made), r.Git.FilesOf(on));
        var clashes = new List<string>();
        foreach (var path in was.Entries.Concat(now.Entries).Select(f => f.Key).Distinct().Where(p => was.IdOf(p) != now.IdOf(p) && files.IdOf(p) != now.IdOf(p)).ToList())
        {
            if (files.IdOf(path) != was.IdOf(path))
            {
                var both = !files.ContainsKey(path) || !now.ContainsKey(path) || IsBinary(files[path]) || IsBinary(now[path]) ? null
                    : Diff.Merge3(was.ContainsKey(path) ? was[path] : "", files[path], now[path], "", "");
                if (both is null or { Conflict: true }) clashes.Add(path);
                else files.Set(path, new GitFile(r.Git.WriteBlob(Encoding.UTF8.GetBytes(both.Text)), files.Get(path)!.Mode, null));
            }
            else if (now.Get(path) is { } mine) files.Set(path, mine);
            else files.Remove(path);
        }
        return clashes.Count > 0 ? (on, clashes) : (r.Git.WriteCommit(r.Git.WriteTree(files), [on], about, r.Git.Commit(on)), []);
    }

    /// <summary>
    /// Puts just what a release of these features would have into such a folder, without making it. Returns the commit it is
    /// at, and what two of them both changed, which can't be put together: the folder isn't touched then.
    /// </summary>
    /// <param name="on">The release it would build on; null for the original code.</param>
    /// <param name="made">What builds make there, by path: what an earlier one left of it goes.</param>
    public (string Commit, List<string> Clashes) PutTogether(string folder, IReadOnlyList<string> features, string? on, IReadOnlyList<string> made)
    {
        var (commit, clashes) = Change(r =>
        {
            var report = r.TrialRelease(features.Select(f => "/" + f).ToList(), on ?? Start(r).Name);
            return report.Release.Conflicts.Count > 0 ? ("", ClashesOf(r, report)) : (r.TrialCommit(report), []);
        });
        if (clashes.Count == 0) Put(folder, commit, made);
        return (commit, clashes);
    }

    /// <summary>Takes in what the project's tests showed of its code, which the code map goes by from then on.</summary>
    public void Learn(TestRecorder tests)
    {
        if (tests.Keep(_repo.Git)) Forget();
    }

    /// <summary>Has a folder hold the files of a commit. What builds left there that git ignores stays, but for <paramref name="made"/>.</summary>
    private void Put(string folder, string commit, IReadOnlyList<string> made)
    {
        if (TaskFolder.Reopen(folder, GitDir) is { } had)
            try
            {
                // In this order what a build changed, or left where the feature has a file now, goes back to the feature's.
                had.MoveTo(commit);
                TaskFolder.Clear(folder, made);
                had.Discard();
                return;
            }
            catch (Exception e) when (e is CgException or IOException or UnauthorizedAccessException) { /* made anew */ }
        TaskFolder.Make(folder, GitDir, commit);
    }

    /// <summary>
    /// A commit, on no branch, with the files of a feature and all it uses: its own branch doesn't have those. The same
    /// files give the same commit.
    /// </summary>
    private static (string Commit, List<string> Clashes) WithUses(Repository r, string feature, string tip, string parts)
    {
        var list = Path.Combine(parts, WrittenList);
        // Left by a removal that couldn't finish: ChangeGraph would refuse to write there.
        if (Directory.Exists(parts) && !File.Exists(list)) TaskFolder.Remove(parts);
        var made = r.ExportFeature(parts, "/" + feature);
        if (made.Conflicts.Count > 0) return (tip, made.Conflicts.Select(c => $"{c.Path}: {c.Name}").Distinct().ToList());
        var own = r.Git.FilesOf(tip);
        var others = made.Along.Select(a => r.Store.GetFeature(a.Name).Tip).OfType<string>().Select(r.Git.FilesOf).ToList();
        // The solution folder's edits come along when it has this feature. They aren't recorded: as the feature has them.
        var edits = made.Edits.ToHashSet(StringComparer.Ordinal);
        var files = new GitFiles();
        foreach (var path in File.ReadLines(list).Where(p => p.Length > 0 && !edits.Contains(p)))
        {
            var at = Path.Combine(parts, path);
            var known = others.Prepend(own).Select(f => f.Get(path)).OfType<GitFile>().ToList();
            if (!File.Exists(at) || known.Find(f => f.Read is null) is not null)
            {
                if (known.Count > 0) files.Set(path, known[0]);
                continue;
            }
            // Most are one feature's as they are: only what was put together from several is new to the repository.
            var bytes = File.ReadAllBytes(at);
            var id = Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {bytes.Length}\0"), .. bytes]));
            files.Set(path, known.Find(f => f.Id == id) ?? new GitFile(r.Git.WriteBlob(bytes), known.Count > 0 ? known[0].Mode : GitFiles.Plain, null));
        }
        foreach (var path in edits)
            if (own.Get(path) is { } was) files.Set(path, was);
        return (r.Git.WriteCommit(r.Git.WriteTree(files), [tip], $"/{feature} with the features it uses, to be checked", r.Git.Commit(tip)), []);
    }
}
