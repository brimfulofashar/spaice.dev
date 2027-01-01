using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;

namespace spaice.dev.Changes;

/// <summary>The copies of a solution that agents read the code of other features in.</summary>
[Part]
public sealed class ReadingCopies(AppData data, TaskBook book, Workers workers) : IFollowsProjects
{
    /// <summary>Where the copies for agents to read go: beside the app's own data, outside every project.</summary>
    public string CopyFolder(string projectId, string of) => Path.Combine(data.DataFolder, "reading", $"{projectId}-{of.Replace('/', '+')}".Replace(':', '-'));

    /// <summary>
    /// The folder holds only the task's feature and those it is in, not the code of the features it uses. When it uses
    /// any, this writes a copy with them all in it, for the agent to read, and returns where; null when it uses none.
    /// </summary>
    public async Task<string?> CopyWithUses(WorkTask t, Project p, Solution s)
    {
        if (Safely(() => FeatureMap.AllUses(s, t.Feature).Count, 0) == 0 && book.AskedOf(t).Count == 0) return null;
        // One for each feature: tasks in several may be at work.
        var folder = CopyFolder(p.Id, t.Feature);
        try
        {
            await Task.Run(() => s.Export(folder, t.Feature));
            return folder;
        }
        catch (Exception ex) when (ex is CgException or IOException or UnauthorizedAccessException)
        {
            t.Say("note", $"{workers.AgentOf(t).Name} works without seeing the code of the features this one uses: {ex.Message}");
            return null;
        }
    }

    /// <summary>The copies of a project for agents to read (see <see cref="CopyFolder"/>), those of earlier versions of the app included.</summary>
    public void Removed(Project p)
    {
        foreach (var copy in Copies(p.Id)) DropCopy(copy);
    }

    public IEnumerable<string> Copies(string projectId)
        => Path.GetDirectoryName(CopyFolder(projectId, "x")) is { } all && Directory.Exists(all)
            ? Directory.EnumerateDirectories(all).Where(d => Path.GetFileName(d) is var name && (name == projectId || name.StartsWith(projectId + "-", StringComparison.Ordinal))).ToList() : [];

    public static void DropCopy(string copy)
    {
        try
        {
            if (!Directory.Exists(copy)) return;
            Directory.Delete(copy, recursive: true);
            File.Delete(copy + ".commit");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only a copy, in the app's own folder */ }
    }
}
