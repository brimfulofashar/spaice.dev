using VersionControl.Engine;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>Tasks at work in folders of their own (see <see cref="TaskFolder"/>), and what they did taken into their features.</summary>
public sealed partial class Solution
{
    /// <summary>The folder's git repository, which the folders of tasks are linked to.</summary>
    private string GitDir => _repo.Git.Dir;

    /// <summary>The newest commit of a feature.</summary>
    public string TipOf(string feature)
        => Feature(feature) is { Remote: false, Tip: { } tip } ? tip
            : Change(r =>
            {
                MakeLocal(r, feature);
                return r.Store.HasFeature(feature) && r.Store.GetFeature(feature).Tip is { } now ? now : throw new CgException($"There is no feature /{feature} any more.");
            });

    /// <summary>Makes a folder with the feature's newest files.</summary>
    public TaskFolder MakeFolder(string folder, string feature) => TaskFolder.Make(folder, GitDir, TipOf(feature));

    /// <summary>Makes a folder with the files of an earlier commit.</summary>
    public TaskFolder MakeFolderAt(string folder, string commit) => TaskFolder.Make(folder, GitDir, commit);

    /// <summary>A task's folder as it was left, or null when it isn't there any more.</summary>
    public TaskFolder? OpenFolder(string folder, string commit) => TaskFolder.Open(folder, GitDir, commit);

    /// <summary>
    /// Records what a task did in its folder, on top of what the feature has by now. When another task's work there
    /// changed the same places, nothing is recorded: the folder then has the feature's newest files with both versions in
    /// them, marked, and <see cref="Recorded.Clashing"/> says where. Null when there are no edits.
    /// </summary>
    /// <param name="follow">Whether the solution folder may go on to the feature, when it has no edits of its own.</param>
    public Recorded? RecordFrom(TaskFolder folder, TaskNotes task, string? reply, bool follow)
    {
        folder.LookAgain();
        var files = folder.DirtyFiles().Count;
        if (files == 0) return null;
        if (folder.Marked() is { Count: > 0 } marked) throw new CgException($"Both versions are still marked in {string.Join(", ", marked.Take(5))}{(marked.Count > 5 ? $" and {marked.Count - 5} more" : "")}.");
        var tree = folder.Stage();
        return Change(r => r.Together("record", () =>
        {
            MakeLocal(r, task.Feature);
            string? id = null;
            try { id = Named(r, task); }
            catch (CgException) { /* only the notes */ }
            var done = r.RecordElsewhere("/" + task.Feature, folder.Commit, tree, task.Title, about: Fitting(reply), task: id, by: task.By);
            var result = done.Recorded ?? NothingRecorded;
            if (r.Store.UnfinishedWorkdir != null) result.Drift.Add(StillOpen);
            try
            {
                // It goes on from what the feature has now.
                folder.Combine(done.Made, done.Together ?? done.Tip, done.Tip);
                if (follow && result.Changes.Count > 0 && r.Store.HasHead && r.Head != task.Feature && r.DirtyFiles().Count == 0) r.Switch("/" + task.Feature);
            }
            // It is recorded by now: said otherwise, it would be recorded a second time.
            catch (Exception e) when (result.Changes.Count > 0 && e is IOException or UnauthorizedAccessException) { result.Drift.Add(StillOpen); }
            return new Recorded(files, result, id) { Clashing = done.Clashing };
        }));
    }

    private static Repository.RecordResult NothingRecorded => new([], [], [], [], null, []);

    private const string StillOpen = "Another program has a file open, so not every file could be written yet. That goes on with the next change.";

    /// <summary>
    /// Moves the solution folder's edits into a task's new folder, when that has the same files to begin with. Returns the
    /// files moved. An edited .gitignore stays there too: without it, what it ignores would count as edits next.
    /// </summary>
    public List<string> MoveEditsTo(TaskFolder folder, string feature)
    {
        Touch();
        if (!IsDirty || Head != feature && !CanCarryTo(feature) || folder.Commit != TipOf(feature)) return [];
        var files = DirtyFiles().ToList();
        folder.Take(this, files);
        var ignores = files.Where(f => Path.GetFileName(f) == ".gitignore").Select(f => Path.Combine(Folder, f)).Where(File.Exists).ToDictionary(f => f, File.ReadAllBytes);
        Change(r =>
        {
            r.Discard();
            foreach (var (file, bytes) in ignores)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes);
            }
            return 0;
        });
        return files;
    }
}
