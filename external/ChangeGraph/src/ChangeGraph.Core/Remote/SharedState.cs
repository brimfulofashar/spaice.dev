using ChangeGraph.Model;
using ChangeGraph.Storage;

namespace ChangeGraph.Remote;

/// <summary>
/// The part of a repository that teammates share: features, releases and change status. (Changes
/// and objects are shared too, but they never change, so they are simply copied.)
/// </summary>
public sealed class SharedState
{
    public Dictionary<string, Feature> Features { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Release> Releases { get; } = new(StringComparer.Ordinal);
    public StatusTable Status { get; set; } = new();

    public static SharedState Empty => new();
}

/// <summary>What a merge did, for the user, and what it means for local releases.</summary>
public sealed class MergeOutcome
{
    public SharedState Result { get; } = new();
    public List<string> Lines { get; } = new();

    /// <summary>Local releases renamed because the remote has a different release of the same name.</summary>
    public Dictionary<string, string> RenamedReleases { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Three-way merge of shared state: base (what was last synced), local and remote. A feature is a
/// set of changes, so concurrent recordings simply combine; a change removed on either side since
/// the base (withdraw, land) stays removed. Releases never change, so they combine too, except two
/// different releases of the same name: the local one is renamed. Nothing here can conflict: what
/// can conflict is code, and that shows up as an ordinary conflict in the feature.
/// </summary>
public static class SharedMerge
{
    public static MergeOutcome Merge(SharedState b, SharedState l, SharedState r, string? head)
    {
        var o = new MergeOutcome();

        // Releases: union; same name with different contents keeps the remote's and renames ours.
        foreach (var (name, rel) in r.Releases) o.Result.Releases[name] = rel;
        foreach (var (name, rel) in l.Releases)
        {
            if (!r.Releases.TryGetValue(name, out var theirs)) { o.Result.Releases[name] = rel; continue; }
            if (SameRelease(rel, theirs)) continue;
            var renamed = name + "-local";
            for (var i = 2; o.Result.Releases.ContainsKey(renamed) || l.Releases.ContainsKey(renamed) || r.Releases.ContainsKey(renamed); i++)
                renamed = $"{name}-local{i}";
            o.RenamedReleases[name] = renamed;
            o.Result.Releases[renamed] = rel;
            o.Lines.Add($"release {name}: the remote has a different release of that name; yours is now '{renamed}'");
        }
        foreach (var (name, rel) in r.Releases.Where(x => !l.Releases.ContainsKey(x.Key)))
            o.Lines.Add($"release {name}: new");

        // Features.
        foreach (var name in b.Features.Keys.Union(l.Features.Keys).Union(r.Features.Keys).OrderBy(n => n, StringComparer.Ordinal))
        {
            b.Features.TryGetValue(name, out var fb);
            l.Features.TryGetValue(name, out var fl);
            r.Features.TryGetValue(name, out var fr);
            var merged = MergeFeature(name, fb, fl, fr, name == head, o.Lines);
            if (merged == null) continue;
            // A local feature built on a release we just renamed follows it.
            if (merged.BaseRelease is { } baseRel && o.RenamedReleases.TryGetValue(baseRel, out var newName)
                && fl?.BaseRelease == baseRel && (fr == null || fr.BaseRelease != baseRel))
                merged.BaseRelease = newName;
            o.Result.Features[name] = merged;
            Describe(name, fl, merged, o.Lines);
        }

        o.Result.Status = MergeStatus(b.Status, l.Status, r.Status);
        return o;
    }

    public static bool SameRelease(Release a, Release b)
        => a.SnapshotHash == b.SnapshotHash && a.ChangeSet.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(b.ChangeSet.OrderBy(x => x, StringComparer.Ordinal));

    private static Feature? MergeFeature(string name, Feature? b, Feature? l, Feature? r, bool isHead, List<string> lines)
    {
        if (l == null && r == null) return null;
        if (b == null)
        {
            if (l == null) return Clone(r!);
            if (r == null) return l;
            return ThreeWay(new Feature { Name = name }, l, r); // created on both sides: combine
        }
        if (l == null)
        {
            if (Same(b, r!)) return null; // deleted here, untouched there
            lines.Add($"/{name}: deleted here but changed on the remote; kept");
            return Clone(r!);
        }
        if (r == null)
        {
            if (isHead)
            {
                lines.Add($"/{name}: deleted on the remote; kept, because it is your current feature");
                return l;
            }
            if (Same(b, l)) { lines.Add($"/{name}: deleted on the remote"); return null; }
            lines.Add($"/{name}: deleted on the remote but changed here; kept");
            return l;
        }
        return ThreeWay(b, l, r);
    }

    private static Feature ThreeWay(Feature b, Feature l, Feature r)
    {
        var inB = b.Changes.ToHashSet();
        var inL = l.Changes.ToHashSet();
        var inR = r.Changes.ToHashSet();
        bool Keep(string id) => !(inB.Contains(id) && (!inL.Contains(id) || !inR.Contains(id)));

        var changes = new List<string>();
        var seen = new HashSet<string>();
        foreach (var id in l.Changes.Concat(r.Changes))
            if (Keep(id) && seen.Add(id)) changes.Add(id);

        var pulls = l.Pulls.ToList();
        foreach (var p in r.Pulls)
            if (!pulls.Any(x => x.From == p.From && x.Symbol == p.Symbol && x.Time == p.Time)) pulls.Add(p);

        // Notices: everyone's, but whether one has been read is personal.
        var notices = l.Notices.ToList();
        foreach (var n in r.Notices)
            if (notices.All(x => x.Id != n.Id))
                notices.Add(new Notice { Id = n.Id, Time = n.Time, Kind = n.Kind, Message = n.Message, Change = n.Change, Read = false });

        return new Feature
        {
            Name = l.Name,
            BaseRelease = Scalar(b.BaseRelease, l.BaseRelease, r.BaseRelease),
            Changes = changes,
            Pulls = pulls,
            Notices = notices.OrderBy(n => n.Time).ToList(),
            Created = l.Created,
        };
    }

    private static T? Scalar<T>(T? b, T? l, T? r)
        => Equals(l, b) ? r : l; // changed here wins over unchanged; changed on both sides: ours

    private static bool Same(Feature a, Feature b)
        => a.BaseRelease == b.BaseRelease
           && a.Changes.ToHashSet().SetEquals(b.Changes)
           && a.Pulls.Count == b.Pulls.Count
           && a.Notices.Select(n => n.Id).ToHashSet().SetEquals(b.Notices.Select(n => n.Id));

    private static Feature Clone(Feature f)
    {
        var c = Json.Deserialize<Feature>(Json.Serialize(f));
        foreach (var n in c.Notices) n.Read = false; // read on someone else's machine, not here
        return c;
    }

    private static void Describe(string name, Feature? before, Feature after, List<string> lines)
    {
        if (before == null) { lines.Add($"/{name}: new ({after.Changes.Count} change(s))"); return; }
        var added = after.Changes.Count(c => !before.Changes.Contains(c));
        var removed = before.Changes.Count(c => !after.Changes.Contains(c));
        var parts = new List<string>();
        if (added > 0) parts.Add($"+{added} change(s)");
        if (removed > 0) parts.Add($"-{removed} change(s)");
        if (after.BaseRelease != before.BaseRelease) parts.Add($"now on {after.BaseRelease}");
        if (parts.Count > 0) lines.Add($"/{name}: {string.Join(", ", parts)}");
    }

    private static StatusTable MergeStatus(StatusTable b, StatusTable l, StatusTable r)
    {
        var result = new StatusTable();
        foreach (var id in l.Changes.Keys.Union(r.Changes.Keys))
        {
            b.Changes.TryGetValue(id, out var sb);
            l.Changes.TryGetValue(id, out var sl);
            r.Changes.TryGetValue(id, out var sr);
            string? J(ChangeStatus? s) => s == null ? null : Json.Serialize(s);
            ChangeStatus? pick;
            if (J(sl) == J(sb)) pick = sr;
            else if (J(sr) == J(sb) || J(sr) == J(sl)) pick = sl;
            else pick = Rank(sl) >= Rank(sr) ? sl : sr; // both changed: the stronger state wins (superseded > revoked > active)
            if (pick != null) result.Changes[id] = pick;
        }
        foreach (var (commit, ids) in l.Imported.Concat(r.Imported))
            result.Imported.TryAdd(commit, ids);
        return result;
    }

    private static int Rank(ChangeStatus? s) => s == null ? -1 : (int)s.State;
}
