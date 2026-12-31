using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

public sealed record FeatureRenameResult(string From, string To, List<string> Renamed, List<string> Notes);
public sealed record FeatureDeleteResult(List<string> Deleted, int UnreleasedChanges, List<string> Notes);

/// <summary>Renaming and deleting features.</summary>
public sealed partial class Repository
{
    /// <summary>
    /// Renames a feature (only its last segment: /main/Feature1 → /main/F1; moving it under another
    /// parent would change what it builds on). Its sub-features move with it, and so does everything
    /// that names it: the current feature, pulls from it, owners of changes it made,and its branch.
    /// </summary>
    public FeatureRenameResult FeatureRename(string input, string newName)
    {
        using var _ = Lock("feature rename");
        var from = Existing(input);
        newName = newName.Trim();
        if (newName.Contains('/'))
            throw new CgException("A rename changes only the last part of the name (e.g. 'feature rename /main/Feature1 F1'); " +
                                  "moving a feature under another parent would change what it builds on");
        if (newName.Length == 0 || newName is "." or ".." || newName.Any(ch => !char.IsLetterOrDigit(ch) && ch is not ('-' or '_' or '.')))
            throw new CgException("Feature names are letters, digits, '-', '_' and '.'");
        var parent = Store.GetFeature(from).Parent;
        // Of a branch like "fix/login", too, only what comes after the last '/'.
        var stem = parent ?? (from.Contains('/') ? from[..from.LastIndexOf('/')] : null);
        var to = stem != null ? stem + "/" + newName : newName;
        if (to == from) throw new CgException($"/{from} already has that name");
        if (Store.GetFeature(from).Remote) throw new CgException($"/{from} is only in {Store.GetFeature(from).Branch} so far; go to it first (cg feature switch /{from})");
        if (Store.HasFeature(to)) throw new CgException($"Feature '/{to}' already exists");

        string Map(string name) => name == from ? to
            : name.StartsWith(from + "/", StringComparison.Ordinal) ? to + name[from.Length..] : name;
        bool Moves(string name) => name == from || name.StartsWith(from + "/", StringComparison.Ordinal);

        var renamed = new List<string>();
        var notes = new List<string>();
        Mutate("feature rename", $"rename feature {from} to {to}", () =>
        {
            var all = Store.AllFeatures().ToList();
            foreach (var f in all.Where(f => Moves(f.Name)))
            {
                Store.DeleteFeatureFile(f.Name);
                renamed.Add(f.Name);
            }
            foreach (var f in all)
            {
                var changed = Moves(f.Name);
                foreach (var p in f.Pulls.Where(p => Moves(p.From)))
                {
                    p.From = Map(p.From);
                    changed = true;
                }
                foreach (var n in f.Needs.Where(n => Moves(n.On)))
                {
                    n.On = Map(n.On);
                    changed = true;
                }
                if (!changed) continue;
                var old = f.Branch;
                f.Name = Map(f.Name);
                if (f.Parent != null) f.Parent = Map(f.Parent);
                if (Moves(old.Replace('+', '/')) && !f.Remote) f.Branch = f.Parent == null ? f.Name : all.First(p => p.Name == f.Parent).Branch + "+" + f.Name[(f.Parent.Length + 1)..];
                if (f.Branch != old && Git.RemoteBranches().Keys.Any(b => NameOfRemote(b) == old)) notes.Add($"the branch {old} is now {f.Branch}; other repositories still have it under its old name until you push it ('cg push') and remove that one ('cg push --remove {old}')");
                Store.SaveFeature(f);
            }

            // Changes keep the feature they were recorded in; their owner follows the rename.
            var status = Store.GetStatus();
            foreach (var f in Store.AllFeatures().Where(f => f.Name == to || f.Name.StartsWith(to + "/", StringComparison.Ordinal)))
                foreach (var id in f.Changes.Where(Store.HasChange))
                {
                    status.Changes.TryGetValue(id, out var st);
                    var owner = st?.Owner ?? Store.GetChange(id).Origin;
                    if (!Moves(owner)) continue;
                    st ??= status.Changes[id] = new ChangeStatus();
                    st.Owner = Map(owner);
                }
            foreach (var st in status.Changes.Values.Where(s => s.Owner != null && Moves(s.Owner)))
                st.Owner = Map(st.Owner!);
            Store.SaveStatus(status);

            if (Moves(Head)) Store.SetHead(Map(Head));
            return 0;
        });
        return new FeatureRenameResult(from, to, renamed.Select(Map).ToList(), notes);
    }

    /// <summary>
    /// Deletes a feature (with -r, its sub-features too). Not the current feature or one it sits in.
    /// Refuses, unless forced, when that would leave recorded work in no release and no other
    /// feature; the changes stay stored either way, and 'cg op undo' brings the feature back. Its
    /// branch goes with it.
    /// </summary>
    public FeatureDeleteResult FeatureDelete(string input, bool recursive = false, bool force = false)
    {
        using var _ = Lock("feature delete");
        var name = Existing(input);
        if (AffectsHead(name))
            throw new CgException(Head == name
                ? $"/{name} is the current feature; switch to another one first"
                : $"/{name} contains the current feature /{Head}; switch out of it first");
        var remote = Store.GetFeature(name) is { Remote: true } there ? there.Branch : null;
        if (remote != null) throw new CgException($"/{name} is only in {remote}; delete it there ('cg push {remote.Split('/')[0]} --remove {NameOfRemote(remote)}')");
        var children = Descendants(name);
        if (children.Count > 0 && !recursive)
            throw new CgException($"/{name} has sub-features ({string.Join(", ", children.Select(c => "/" + c.Name))}); " +
                                  "delete them too with -r");
        var doomed = children.Select(c => c.Name).Append(name).ToHashSet(StringComparer.Ordinal);

        // Work that would be left nowhere: in a deleted feature, but in no release and no other feature.
        var kept = Store.AllReleases().SelectMany(r => r.ChangeSet).ToHashSet();
        foreach (var f in Store.AllFeatures().Where(f => !doomed.Contains(f.Name))) kept.UnionWith(f.Changes);
        var orphaned = Store.AllFeatures().Where(f => doomed.Contains(f.Name)).SelectMany(f => f.Changes)
            .Where(id => !kept.Contains(id)).Distinct().ToList();
        if (orphaned.Count > 0 && !force)
        {
            var groups = orphaned.Where(Store.HasChange).Select(Store.GetChange).GroupBy(c => c.Group).Select(g => g.First().Intent).Take(5);
            throw new CgException($"/{name} has {orphaned.Count} change(s) that are in no release and no other feature " +
                                  $"({string.Join("; ", groups)}). Delete anyway with --force; 'cg op undo' brings it back.");
        }

        var notes = Store.AllFeatures().Where(f => !doomed.Contains(f.Name))
            .SelectMany(f => f.Needs.Where(n => doomed.Contains(n.On)).Select(n => $"/{f.Name} needs /{n.On}: a release of it will lack that")).ToList();
        Mutate("feature delete", $"delete feature {name}" + (children.Count > 0 ? $" and {children.Count} sub-feature(s)" : ""), () =>
        {
            foreach (var f in doomed) Store.DeleteFeatureFile(f);
            return 0;
        });
        if (orphaned.Count > 0) notes.Add($"{orphaned.Count} change(s) are now in no feature; they stay stored ('cg op undo' brings the feature back)");
        return new FeatureDeleteResult(doomed.OrderBy(n => n, StringComparer.Ordinal).ToList(), orphaned.Count, notes);
    }
}
