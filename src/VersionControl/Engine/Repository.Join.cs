using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

// What others did on the same feature, brought together with what was done here.
public sealed partial class Repository
{
    /// <param name="Changes">How many came in.</param>
    /// <param name="Moved">Whether there was nothing here that they did not have.</param>
    public sealed record JoinResult(int Changes, bool Moved, List<string> Kept, List<string> Conflicts);

    /// <summary>A commit that a feature's next one follows, too.</summary>
    private (string Feature, string Tip, string From)? _joining;

    /// <summary>
    /// Brings a feature together with a commit that others made on the same branch: the changes of both, without those
    /// that one of them has taken out.
    /// </summary>
    /// <param name="from">What to call the other side: "origin".</param>
    /// <param name="clean">Only when both sides fit together: otherwise nothing is done, and the result says where they don't.</param>
    public JoinResult? Join(string feature, string tip, string from, bool clean = false)
    {
        using var _ = Lock("fetch");
        feature = Existing(feature);
        var mine = Store.GetFeature(feature);
        if (mine.Remote || mine.Tip == null) throw new CgException($"/{feature} is not a branch here");
        if (Git.IsAncestor(tip, mine.Tip)) return null;
        if (AffectsHead(feature)) EnsureClean();
        var kept = new List<string>();
        var forward = Git.IsAncestor(mine.Tip, tip);
        try
        {
            return Mutate("fetch", $"bring what {from} has of {feature} into it", () =>
            {
                List<Change> New(Feature before, Feature after) => after.Changes.Except(before.Changes).Select(Store.GetChange).ToList();
                if (forward)
                {
                    TakeBranch(mine.Branch, tip, remote: false, new List<string>());
                    var now = Store.GetFeature(feature);
                    return new JoinResult(New(mine, now).Count, true, kept, new());
                }
                try { Learn(tip, feature); }
                catch (CannotRead e) { throw new CgException($"What {from} has of /{feature} cannot be read: {e.Message}"); }
                var here = StandsFor(mine.Tip);
                var (release, all) = BothOf(here, StandsFor(tip), Git.Split(mine.Tip, tip), kept);

                var f = Store.GetFeature(feature);
                var parents = new HashSet<string>();
                if (f.Parent != null)
                {
                    parents.UnionWith(FullSet(Store.GetFeature(f.Parent)));
                    parents.UnionWith(Whole(here).Except(f.Changes));
                }
                else
                {
                    f.BaseRelease = release;
                    parents.UnionWith(Store.GetRelease(release).ChangeSet);
                }
                var own = all.Where(c => !parents.Contains(c)).ToHashSet();
                f.Changes = f.Changes.Where(own.Contains).Concat(own.Except(f.Changes).Select(Store.GetChange).OrderBy(c => c.Time).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c => c.Id)).ToList();
                Store.SaveFeature(f);
                _joining = (feature, tip, from);
                var news = New(mine, f);
                var snap = _materializer.Build(FullSet(f));
                if (clean && snap.Conflicts.Count > 0) throw new Clash(PathsOf(snap));
                if (news.Count is > 0 and < 500)
                    try { NotifyChangedUnderYou(feature, SnapshotAt(mine.Tip), news); } catch (CgException) { /* only news to others */ }
                return new JoinResult(news.Count, false, kept, PathsOf(snap));
            });
        }
        catch (Clash c) { return new JoinResult(0, false, new(), c.Paths); }
        finally { _joining = null; }

        static List<string> PathsOf(Snapshot snap) => snap.Conflicts.Select(c => c.Path).Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Takes back a join that was only to be made if it fits.</summary>
    private sealed class Clash(List<string> paths) : Exception
    {
        public List<string> Paths { get; } = paths;
    }

    /// <summary>The release and all changes of two lines of history, without those that one of them has taken out since they parted.</summary>
    /// <param name="kept">Gets what was taken out and is needed all the same.</param>
    private (string Base, HashSet<string> All) BothOf((string Base, HashSet<string> Changes) here, (string Base, HashSet<string> Changes) there, string? split, List<string> kept)
    {
        var both = Combine(here, there);
        var all = Whole(both);
        // What was there when the two parted, and one of them has no more, was taken out on purpose.
        if (split != null && Store.KnowsCommit(split))
        {
            var had = Whole(StandsFor(split));
            var release = Store.GetRelease(both.Base).ChangeSet.ToHashSet();
            var gone = had.Except(Whole(here)).Union(had.Except(Whole(there))).Where(c => all.Contains(c) && !release.Contains(c)).ToHashSet();
            all.ExceptWith(gone);
            // Unless something new needs it.
            var back = Closure(all.SelectMany(c => Store.GetChange(c).DependencyIds.Where(gone.Contains)), all, c => c.DependencyIds.Where(gone.Contains)).ToList();
            kept.AddRange(back.Select(c => Store.GetChange(c).Summary));
            all.UnionWith(back);
        }
        return (both.Base, all);
    }

    /// <summary>What another repository has of the features here that is not in them: feature → its commit there. A feature comes after the one it is part of.</summary>
    public List<(Feature Feature, string Tip, int Commits)> Behind(string remote)
    {
        var there = Git.RemoteBranches();
        return Store.AllFeatures().Where(f => !f.Remote && f.Tip != null).OrderBy(f => f.Depth).ThenBy(f => f.Name, StringComparer.Ordinal)
            .Where(f => there.TryGetValue(remote + "/" + f.Branch, out var tip) && tip != f.Tip && !Git.IsAncestor(tip, f.Tip!))
            .Select(f => (f, there[remote + "/" + f.Branch], Git.CountSince(Git.Split(f.Tip!, there[remote + "/" + f.Branch]) ?? there[remote + "/" + f.Branch], there[remote + "/" + f.Branch], 1000))).ToList();
    }

    /// <summary>What was fetched for some features, or for those they are in, and is not in them: a release is made without it.</summary>
    private List<WaitingWork> WaitingFor(IEnumerable<string> features)
    {
        var names = features.Where(Store.HasFeature).SelectMany(f => Ancestry(Store.GetFeature(f))).Where(f => f.Branch.Length > 0).DistinctBy(f => f.Name).ToDictionary(f => f.Name, f => Git.RemoteOf(f.Branch) ?? "origin", StringComparer.Ordinal);
        return names.Values.Distinct().Order(StringComparer.Ordinal).SelectMany(remote => Behind(remote).Where(b => names.GetValueOrDefault(b.Feature.Name) == remote).Select(b => new WaitingWork(b.Feature.Name, remote, b.Commits))).ToList();
    }
}
