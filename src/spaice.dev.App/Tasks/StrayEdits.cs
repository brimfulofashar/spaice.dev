using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Model;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Tasks;

/// <summary>Edits of a task in files that mainly belong to other features: the user says where they go.</summary>
[Part]
public sealed class StrayEdits(AppData data, Activity activity, Notices notices, Workers workers, FeatureMap map, TaskFolders folders) : IFollowsTasks, IKnowsTasks
{
    public void Begins(WorkTask t) => ForgetStrays(t.Id);

    // ---------- edits that belong elsewhere ----------

    private readonly Dictionary<string, List<(string Path, string Feature)>> _strays = new(StringComparer.Ordinal);

    /// <summary>The edited files of a task that mainly belong to other features, since it was to be marked as done: the user says where they go.</summary>
    public IReadOnlyList<(string Path, string Feature)> StraysOf(WorkTask t) => t.Done || workers.IsBusy(t) ? [] : _strays.GetValueOrDefault(t.Id) ?? [];

    public void KeepStrays(WorkTask t, List<(string Path, string Feature)> strays) => _strays[t.Id] = strays;

    /// <summary>The user has said where they go, or it no longer matters; whether there were any.</summary>
    public bool ForgetStrays(string task) => _strays.Remove(task);

    /// <summary>Which edits of a task are in files that mainly belong to a feature beside its own, and that its feature hasn't changed before.</summary>
    public List<(string Path, string Feature)> FindStrays(WorkTask t, TaskFolder folder, Solution s)
    {
        var feature = t.Feature;
        var owners = map.OwnersOf(t.Project);
        if (owners.Count == 0) return [];
        return Safely(() =>
        {
            var found = folder.DirtyFiles().Where(f => owners.TryGetValue(f, out var o) && o != feature && s.HasFeature(o)
                    && !feature.StartsWith(o + "/", StringComparison.Ordinal) && !o.StartsWith(feature + "/", StringComparison.Ordinal))
                .Select(f => (Path: f, Feature: owners[f])).ToList();
            if (found.Count == 0) return found;
            var own = s.OwnFiles(feature);
            return found.Where(x => !own.ContainsKey(x.Path)).ToList();
        }, []);
    }

    public static string StrayText(WorkTask t, IReadOnlyList<(string Path, string Feature)> strays)
        => $"“{t.Title}” changed files that mainly belong to {(strays.Select(x => x.Feature).Distinct().Count() == 1 ? "another feature" : "other features")}: "
           + string.Join("; ", strays.GroupBy(x => x.Feature).Select(g => $"{string.Join(", ", g.Take(5).Select(x => x.Path))}{(g.Count() > 5 ? $" and {g.Count() - 5} more" : "")} (/{g.Key})")) + ".";

    /// <summary>Moves edits into tasks of the features their files belong to, one in each feature, to be recorded there. Null when they can't be: why is told.</summary>
    public async Task<List<WorkTask>?> MoveStrays(WorkTask t, TaskFolder folder, List<(string Path, string Feature)> strays, Project p, Solution s)
    {
        var made = new List<WorkTask>();
        // The window doesn't close while edits are between two folders.
        using var recording = activity.Records(t.Id);
        try
        {
            data.Commit();
            foreach (var group in strays.GroupBy(x => x.Feature))
            {
                var r = new WorkTask { Id = NewId("t-"), Node = Tree.NodeId(p.Id, group.Key), Title = t.Title, Unnamed = t.Unnamed, Time = Now, AskedBy = t.Id, Own = true, Reply = t.Reply };
                var there = await Task.Run(() => s.MakeFolder(folders.FolderPath(r), group.Key));
                folders.KeepFolder(r, there);
                r.Base = there.Commit;
                made.Add(r);
                if (group.Select(x => x.Path).FirstOrDefault(f => there.DiskText(f) != folder.BaseText(f)) is { } other)
                    throw new CgException($"{other} is another file in /{group.Key} by now, so the edit can't be moved there as it is. /done here records it with this task.");
            }
            foreach (var r in made)
            {
                var files = strays.Where(x => x.Feature == r.Feature).Select(x => x.Path).ToList();
                var there = folders.FolderOf(r)!;
                await Task.Run(() => folder.Give(there, files));
                r.Edited = true;
                r.Say("note", $"Moved here from “{t.Title}” in /{t.Feature}: {string.Join(", ", files.Take(10))}{(files.Count > 10 ? ", …" : "")}.");
                t.Say("note", $"Moved to /{r.Feature}, and recorded there: {string.Join(", ", files.Take(10))}{(files.Count > 10 ? ", …" : "")}.");
                data.D.Tasks.Add(r);
            }
            await folders.LookAt(t);
            return made;
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            foreach (var r in made.Where(r => !data.D.Tasks.Contains(r))) folders.DropFolder(r);
            notices.Fail(ex.Message);
            return null;
        }
    }

    public IEnumerable<TaskState> StatesOf(WorkTask t)
    {
        if (StraysOf(t) is { Count: > 0 } strays)
            yield return new(90, "changed other features' files", WorkKind.You, "changed other features' files", string.Join(", ", strays.Take(3).Select(x => $"{x.Path} (/{x.Feature})")));
    }
}
