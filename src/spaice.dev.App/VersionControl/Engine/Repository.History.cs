using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

/// <summary>What has happened to one symbol, wherever it happened.</summary>
/// <param name="Name">What it is called now, or was last, with what it is in: "Order.Refund".</param>
/// <param name="In">The feature it was found in when the current one does not have it; "" when it is gone from there, too.</param>
/// <param name="Left">Changes to it that no feature or release has any more: undone, withdrawn, or of a deleted feature.</param>
public sealed record SymbolHistory(string Name, string Kind, string Path, string? In, List<SymbolChange> Changes, int Left);

/// <param name="Release">The first release that has it.</param>
/// <param name="Features">The features that have it as their own.</param>
/// <param name="Here">Whether the current feature has it.</param>
public sealed record SymbolChange(Change Change, string? Release, List<string> Features, bool Here);

// Why something is as it is: the changes behind a symbol.
public sealed partial class Repository
{
    /// <summary>The changes to a symbol and what is in it, the newest first, under all the names it has had and from every feature.</summary>
    /// <param name="name">As for 'cg deps deny': "Refund", "Order.Refund" or a file; also a name that something had once.</param>
    /// <returns>More than one when several things that are gone had the name.</returns>
    public List<SymbolHistory> History(string name, string? feature = null)
    {
        var here = feature != null ? Existing(feature) : Head;
        var all = Store.AllChanges().ToList();
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var op in all.SelectMany(c => c.Ops).Where(o => o.Kind == OpKind.UnitAdd && o.Parent != null)) parents.TryAdd(op.Unit, op.Parent!);
        if (Search(name, here) is { } found)
        {
            var (snap, unit, at) = found;
            return [Of(snap, unit.Id, Called(snap, unit), unit.Kind, unit.Path, at == here ? null : at)];
        }

        // Nothing has this name now: what had it?
        var last = name[(name.LastIndexOf('.') + 1)..];
        var now = _materializer.Build(FullSet(Store.GetFeature(here)));
        var once = all.OrderByDescending(c => c.Time).SelectMany(c => c.Ops).Where(o => o.Kind is OpKind.UnitAdd or OpKind.Rename or OpKind.UnitRemove && (o.Name == last || o.OldName == last))
            .DistinctBy(o => now.Resolve(o.Unit)).Select(o =>
            {
                if (now.Units.TryGetValue(now.Resolve(o.Unit), out var u)) return Of(now, u.Id, Called(now, u), u.Kind, u.Path, null);
                var made = all.SelectMany(c => c.Ops).FirstOrDefault(x => x.Kind == OpKind.UnitAdd && x.Unit == o.Unit) ?? o;
                return Of(now, o.Unit, last, made.UnitKind ?? "", made.Path ?? "", "");
            }).Where(h => h.Changes.Count > 0).Take(10).ToList();
        return once.Count > 0 ? once : throw new CgException($"Nothing is or was called '{name}' (use a name such as Order.Refund, or a file)");

        SymbolHistory Of(Snapshot snap, string unit, string called, string kind, string path, string? elsewhere)
        {
            // What is in it now, what was in it once, and what was made elsewhere and is one with it here.
            var inside = snap.SelfAndDescendants(unit).Select(u => u.Id).Append(unit).ToHashSet(StringComparer.Ordinal);
            var known = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool Belongs(string id, int depth = 0)
            {
                if (known.TryGetValue(id, out var yes)) return yes;
                var one = snap.Resolve(id);
                return known[id] = inside.Contains(id) || inside.Contains(one)
                    // One that is somewhere else now is not in it any more.
                    || !snap.Units.ContainsKey(one) && depth < 64 && parents.TryGetValue(id, out var p) && Belongs(p, depth + 1);
            }
            var about = all.Where(c => c.Touches.Any(t => Belongs(t))).ToList();
            var releases = Store.AllReleases().Select(r => (r.Name, Set: r.ChangeSet.ToHashSet())).ToList();
            var features = Store.AllFeatures().Select(f => (f.Name, Own: f.Changes.ToHashSet())).ToList();
            var mine = FullSet(Store.GetFeature(here));
            var changes = about.Select(c => new SymbolChange(c, releases.FirstOrDefault(r => r.Set.Contains(c.Id)).Name, features.Where(f => f.Own.Contains(c.Id)).Select(f => f.Name).Order(StringComparer.Ordinal).ToList(), mine.Contains(c.Id)))
                .Where(c => c.Release != null || c.Features.Count > 0).OrderByDescending(c => c.Change.Time).ThenBy(c => c.Change.Group, StringComparer.Ordinal).ThenBy(c => c.Change.Id, StringComparer.Ordinal).ToList();
            return new SymbolHistory(called, kind, path, elsewhere, changes, about.Count - changes.Count);
        }
    }
}
