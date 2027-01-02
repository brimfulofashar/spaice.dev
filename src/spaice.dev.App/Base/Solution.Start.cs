using VersionControl.Engine;
using VersionControl.Model;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>The trunk has commits newer than the code features start from.</summary>
/// <param name="Start">The release features start from now.</param>
/// <param name="Commits">How many commits the trunk is further.</param>
/// <param name="Working">The features with work in them already: while there are any, the start stays where it is.</param>
public sealed record TrunkAhead(string Start, int Commits, List<string> Working)
{
    /// <summary>Whether features can start from the trunk as it is now.</summary>
    public bool CanMove => Working.Count == 0;
}

/// <summary>
/// The code features start from: r0, the code there was when ChangeGraph was started, until the trunk has moved on with
/// commits that aren't releases and features are to start from there. That is a release of its own (r1, r2…) which holds
/// only the trunk's own commits, and whose commit is the trunk's: no history is rewritten, and it is a tag, so whoever
/// clones the repository starts from there too.
/// </summary>
public sealed partial class Solution
{
    /// <summary>The release of the original code: what every top-level feature starts at.</summary>
    public string StartName => Cached("start", r => Start(r).Name);

    /// <summary>When the original code was committed.</summary>
    public DateTimeOffset StartTime => Cached("startTime", r => Tuple.Create(r.Git.Commit(r.Store.AllReleases().First(x => x.On is null).Commit).Time)).Item1;

    /// <summary>Whether a release is the original code, as it is now or as it was before the start was moved.</summary>
    public bool IsStart(Release release) => release.On is null || release.Features.Count > 0 && release.Features.Keys.All(IsTrunk);

    private Release Start(Repository r)
    {
        var all = r.Store.AllReleases().ToList();
        var at = all.First(x => x.On is null);
        while (all.Find(x => x.On == at.Name && IsStart(x)) is { } next) at = next;
        return at;
    }

    /// <summary>Every release of the original code: the first one, and each the start was moved to.</summary>
    private List<Release> Starts(Repository r) => r.Store.AllReleases().Where(IsStart).ToList();

    /// <summary>How many commits lie between two: kept, since counting them reads the history, and they never change.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string), int> _between = new();

    /// <summary>What the trunk has that features don't start with; null when it has nothing newer.</summary>
    public TrunkAhead? Ahead => Cached("ahead", r => Tuple.Create(ReadAhead(r))).Item1;

    private TrunkAhead? ReadAhead(Repository r)
    {
        if (r.Git.Branches().GetValueOrDefault(Trunk) is not { } tip) return null;
        var releases = r.Store.AllReleases().ToList();
        // On a release, the trunk holds features' work, which is not a start for others.
        if (releases.Exists(x => x.Commit == tip)) return null;
        var start = Start(r);
        if (!r.Git.IsAncestor(start.Commit, tip)) return null;
        var commits = _between.GetOrAdd((start.Commit, tip), _ =>
        {
            var had = r.Git.History(start.Commit).ToHashSet(StringComparer.Ordinal);
            return r.Git.History(tip).Count(c => !had.Contains(c));
        });
        return new TrunkAhead(start.Name, commits, ReadWorking(r));
    }

    /// <summary>The features with work in them, or whose work is in a release: while there are any, the code features start from stays as it is.</summary>
    public List<string> Working => Cached("working", ReadWorking);

    private List<string> ReadWorking(Repository r)
    {
        var working = r.Store.AllFeatures().Where(f => !IsTrunk(f.Name) && f.Changes.Count > 0).Select(f => f.Name).Order(StringComparer.Ordinal).ToList();
        // A release's work is on the trunk, below its newer commits, even when the features it was made of are gone.
        return working.Count > 0 ? working : r.Store.AllReleases().Where(x => !IsStart(x)).SelectMany(x => x.Features.Keys).Distinct().Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Makes the trunk as it is now the code features start from, and moves the features there are, which have no work yet,
    /// onto it. Returns the name of the new start.
    /// </summary>
    public string StartFromTrunk()
        => Change(r =>
        {
            if (ReadAhead(r) is not { } ahead) return Start(r).Name;
            if (!ahead.CanMove)
                throw new CgException($"Features start from {ahead.Start}, and some have work already ({string.Join(", ", ahead.Working.Take(5).Select(f => "/" + f))}), so the start stays there.");
            if (r.Store.HasHead && r.Head != Trunk && r.DirtyFiles() is { Count: > 0 } edited)
                throw new CgException($"The folder has edits not recorded yet ({string.Join(", ", edited.Take(5))}). Record or discard them first.");
            var tip = r.Git.Branches()[Trunk];
            var n = 1;
            while (r.Store.HasRelease("r" + n) || r.Git.TagIds().ContainsKey("r" + n)) n++;
            var name = "r" + n;
            // As ChangeGraph writes the tag of a release made elsewhere, which it then takes in as one: its own way to make
            // a release writes a commit of its own, and the trunk would have to leave its history for that.
            var tag = r.Git.WriteTag(name, tip,
                $"Release {name}\n\n{Trunk} as it was when features were to start from it.\n\n"
                + $"ChangeGraph-Release: {name}\nChangeGraph-Base: {ahead.Start}\nChangeGraph-Feature: {Trunk} {tip}\n");
            r.Git.Move([("refs/tags/" + name, null, tag)], "spaice: features start from " + Trunk);
            r.Together("git", () => 0);
            if (!r.Store.HasRelease(name))
            {
                r.Git.Move([("refs/tags/" + name, tag, null)], "spaice: not a start");
                throw new CgException($"ChangeGraph couldn't take {Trunk} as the start: {r.Notes.LastOrDefault() ?? "it gave no reason"}");
            }
            foreach (var f in r.Store.AllFeatures().Where(f => !IsTrunk(f.Name) && f.Parent is null).Select(f => f.Name).ToList())
            {
                MakeLocal(r, f);
                r.Rebase("/" + f, name);
            }
            return name;
        });

    /// <summary>The commit features start at, or, with <paramref name="trunk"/>, where the trunk is now.</summary>
    public string StartCommit(bool trunk = false)
        => Cached("startCommit:" + trunk, r => trunk && r.Git.Branches().GetValueOrDefault(Trunk) is { } tip ? tip : Start(r).Commit);
}
