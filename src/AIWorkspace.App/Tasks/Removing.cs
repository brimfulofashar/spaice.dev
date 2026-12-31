using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;

namespace AIWorkspace.App.Tasks;

/// <summary>Takes tasks away for good, with their folders and what only they asked for.</summary>
[Part]
public sealed class Removing(AppData data, Solutions solutions, TaskFolders folders, JobList jobs, Hooks hooks)
{
    public void RemoveTasks(List<string> ids)
    {
        var s = ids.ToHashSet();
        // What a task only asked for goes with it; what was begun stays.
        s.UnionWith(data.D.Tasks.Where(t => t is { AskedBy: { } by, Queued: not null } && s.Contains(by)).Select(t => t.Id).ToList());
        var projects = data.D.Tasks.Where(t => s.Contains(t.Id)).Select(t => t.Project).Distinct().ToList();
        foreach (var t in data.D.Tasks.Where(t => s.Contains(t.Id)))
        {
            folders.DropFolder(t);
            folders.DropKept(t);
        }
        foreach (var t in data.D.Tasks.Where(t => t.Handing is { } h && s.Contains(h.Task) && !s.Contains(t.Id)).ToList())
        {
            if (!t.StopWaiting()) continue;
            t.Say("note", "The task with the change this one waited for was deleted. Say how to go on.");
            jobs.JobEnds(t, null);
        }
        data.D.Tasks.RemoveAll(t => s.Contains(t.Id));
        foreach (var p in projects.Where(p => solutions.Proj(p) is not null))
            foreach (var x in hooks.Of<IFollowsTasks>()) x.Freed(p);
    }
}
