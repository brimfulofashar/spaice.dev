using System.Security.Cryptography;
using System.Text;
using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>What is recorded in a feature, in a folder of its own to be checked there.</summary>
public sealed partial class Solution
{
    /// <summary>What ChangeGraph keeps in a folder it writes a feature to: the files that are from it.</summary>
    private const string WrittenList = ".cg-export";

    /// <summary>
    /// Puts what is recorded in a feature into a folder like those of tasks (see <see cref="TaskFolder"/>), made when it isn't
    /// there. Only files that differ are written, and what builds left there that git ignores stays, so the next build
    /// has little to do. Returns the feature's newest commit, and what it and the features it uses both changed, which
    /// can't be put together: the folder isn't touched then.
    /// </summary>
    /// <param name="parts">Where to put the feature together with those it uses, on the way; null when it uses none.</param>
    public (string Tip, List<string> Clashes) PutRecorded(string folder, string feature, string? parts)
    {
        var tip = TipOf(feature);
        var commit = tip;
        if (parts is not null)
        {
            (commit, var clashes) = Change(r => WithUses(r, feature, tip, parts));
            if (clashes.Count > 0) return (tip, clashes);
        }
        Put(folder, commit, []);
        return (tip, []);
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
