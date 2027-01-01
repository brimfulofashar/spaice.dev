using spaice.dev.App.Model;

namespace spaice.dev.App.Base;

/// <summary>Takes tasks away for good, with what only they asked for. What else there is of them goes with them: see <see cref="IFollowsTasks.Removed"/>.</summary>
[Part]
public sealed class Removing(AppData data, Solutions solutions, Hooks hooks)
{
    public void RemoveTasks(List<string> ids)
    {
        var s = ids.ToHashSet();
        // What a task only asked for goes with it; what was begun stays.
        s.UnionWith(data.D.Tasks.Where(t => t is { AskedBy: { } by, Queued: not null } && s.Contains(by)).Select(t => t.Id).ToList());
        var gone = data.D.Tasks.Where(t => s.Contains(t.Id)).ToList();
        data.D.Tasks.RemoveAll(t => s.Contains(t.Id));
        var others = hooks.Of<IFollowsTasks>();
        foreach (var t in gone)
            foreach (var x in others) x.Removed(t);
        foreach (var p in gone.Select(t => t.Project).Distinct().Where(p => solutions.Proj(p) is not null))
            foreach (var x in others) x.Freed(p);
    }
}
