using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Changes;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>Edits of a task in files that mainly belong to other features: the user says where they go.</summary>
[Part]
public sealed class StrayEdits(AppData data, Activity activity, Notices notices, Workers workers, FeatureMap map, TaskFolders folders, Solutions solutions, Completing completing)
    : IFollowsTasks, IKnowsTasks, IBeforeRecording
{
    public void Begins(WorkTask t) => _strays.Remove(t.Id);

    public void Rejected(WorkTask t) => _strays.Remove(t.Id);

    /// <summary>Asks where edits go that are in files of other features, or moves them there.</summary>
    public async Task<bool> MayRecord(WorkTask t, TaskFolder? folder, string? answer)
    {
        if (folder is not null && answer != "here" && solutions.Proj(t.Project) is { } p && solutions.Sol(p.Id) is { } s && FindStrays(t, folder, s) is { Count: > 0 } elsewhere)
        {
            if (answer is null)
            {
                _strays[t.Id] = elsewhere;
                notices.Fail(StrayText(t, elsewhere) + " /done here records them with this task.", elsewhere.Select(x => x.Feature).Distinct().ToList() is [var one] ? $"Move to /{one}" : "Move them there", () => _ = completing.MarkDone(t.Id, "move"));
                return false;
            }
            if (await MoveStrays(t, folder, elsewhere, p, s) is not { } moved) return false;
            // They are described while this one is recorded.
            foreach (var r in moved) activity.GoesOn(completing.MarkDone(r.Id, "here"));
        }
        // The user has said where they go, or it no longer matters.
        if (_strays.Remove(t.Id)) notices.Problem = null;
        return true;
    }

    // ---------- edits that belong elsewhere ----------

    private readonly Dictionary<string, List<(string Path, string Feature)>> _strays = new(StringComparer.Ordinal);

    /// <summary>The edited files of a task that mainly belong to other features, since it was to be marked as done: the user says where they go.</summary>
    public IReadOnlyList<(string Path, string Feature)> StraysOf(WorkTask t) => t.Done || workers.IsBusy(t) ? [] : _strays.GetValueOrDefault(t.Id) ?? [];

    /// <summary>Which edits of a task are in files that mainly belong to a feature beside its own, and that its feature hasn't changed before.</summary>
    private List<(string Path, string Feature)> FindStrays(WorkTask t, TaskFolder folder, Solution s)
    {
        var feature = t.Feature;
        var owners = map.OwnersOf(t.Project);
        // Work on main is for all of them.
        if (t.Works || owners.Count == 0) return [];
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
    private async Task<List<WorkTask>?> MoveStrays(WorkTask t, TaskFolder folder, List<(string Path, string Feature)> strays, Project p, Solution s)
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
