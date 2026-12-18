using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

public sealed partial class WorkspaceStore
{
    /// <summary>
    /// Recordings in the repository that no task here made (recorded with the cg command line, or on another computer and
    /// pulled) become done tasks in the feature they were recorded in, so their files show in Changes and History like
    /// any other. Each is adopted once: a task deleted afterwards doesn't come back. The original files that started the
    /// repository are not adopted (History shows them as "the original file"). Returns whether any task was added.
    /// </summary>
    private bool Adopt(Project p, Solution s)
    {
        var owned = D.Tasks.Where(t => ProjectOf(t) == p.Id).SelectMany(t => t.Recordings).Select(r => r.Group).ToHashSet(StringComparer.Ordinal);
        owned.UnionWith(p.Adopted);
        var features = s.Features();
        var names = features.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var lastPush = s.Repo.Store.AllOperations().Where(o => o.Command == "push").Select(o => o.Time).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        var added = false;
        foreach (var g in s.AllChanges().Values.Where(c => c.Origin != Imported && c.Group.Length > 0).GroupBy(c => c.Group)
                     .OrderBy(g => g.Min(c => c.Time)))
        {
            if (owned.Contains(g.Key)) continue;
            var changes = g.OrderBy(c => c.Time).ToList();
            var first = changes[0];
            // The feature it was recorded in or, if that's gone, one that has it now; none: it's only in a release.
            var feature = names.Contains(first.Origin) ? first.Origin
                : features.FirstOrDefault(f => changes.Any(c => f.Changes.Contains(c.Id)))?.Name;
            if (feature is null) continue;
            var time = first.Time.ToUnixTimeMilliseconds();
            var title = first.Intent is { Length: > 0 } intent ? intent : first.Summary;
            var files = changes.SelectMany(s.PathsOf).Distinct().ToList();
            D.Tasks.Add(new WorkTask
            {
                Id = NewId("t-"),
                Node = NodeId(p.Id, feature),
                Title = title,
                Time = time,
                Done = true,
                Recordings = [new Recording { Group = g.Key, Time = time, Pushed = p.Remote is not null && lastPush >= changes[^1].Time }],
                Messages =
                [
                    new Message
                    {
                        Who = "note", Time = time,
                        Text = $"Recorded outside this app{(first.Author is { Length: > 0 } a ? " by " + a : "")}, into /{first.Origin}: " +
                               $"{Plural(files.Count, "file")} ({string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")}).",
                    },
                ],
            });
            p.Adopted.Add(g.Key);
            added = true;
        }
        return added;
    }
}
