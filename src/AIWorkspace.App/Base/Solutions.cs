using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Trouble;

namespace AIWorkspace.App.Base;

/// <summary>The projects and the ChangeGraph repository of each, opened when it is first asked for.</summary>
[Part]
public sealed class Solutions(AppData data, Hooks hooks)
{
    private readonly Dictionary<string, Solution?> _solutions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _openErrors = new(StringComparer.Ordinal);

    // ---------- solutions ----------

    /// <summary>The project's ChangeGraph repository, or null when its folder can't be opened (see <see cref="ProjectProblem"/>).</summary>
    public Solution? Sol(string? projectId)
    {
        if (projectId is null || Proj(projectId) is not { } p) return null;
        if (_solutions.TryGetValue(p.Id, out var open)) return open;
        Solution? s = null;
        try
        {
            if (!Directory.Exists(p.Folder)) _openErrors[p.Id] = $"The folder {p.Folder} is not there.";
            else if (Solution.IsRepository(p.Folder)) s = Solution.Open(p.Folder);
            else _openErrors[p.Id] = Solution.HasEarlierData(p.Folder)
                ? $"{p.Folder} was made with an earlier ChangeGraph (its .cg folder), which spaice no longer reads. To start it afresh, remove the project here and open the folder again: the .cg folder is left as it is."
                : $"ChangeGraph hasn't been started in {p.Folder}. Remove the project here and open the folder again to start it.";
        }
        catch (Exception e)
        {
            _openErrors[p.Id] = e.Message;
        }
        if (s is not null)
        {
            _openErrors.Remove(p.Id);
            if (Safely(() => Took(p, s), false)) data.Save();
        }
        return _solutions[p.Id] = s;
    }

    /// <summary>Has the other parts take in what a repository holds. Returns whether something is to be saved.</summary>
    public bool Took(Project p, Solution s) => hooks.Of<IFollowsProjects>().Count(x => x.Opened(p, s)) > 0;

    /// <summary>What went wrong with a project's repository.</summary>
    public void Fails(string projectId, string why) => _openErrors[projectId] = why;

    /// <summary>A project's repository that was opened, or made, for it.</summary>
    public void Opened(string projectId, Solution s) => _solutions[projectId] = s;

    /// <summary>The project is taken off the list.</summary>
    public void Closed(string projectId) => _solutions.Remove(projectId);

    /// <summary>Why the project's folder could not be opened, if it couldn't.</summary>
    public string? ProjectProblem(string projectId) => Sol(projectId) is null ? _openErrors.GetValueOrDefault(projectId) : null;

    // ---------- projects and tasks ----------

    public Project? Proj(string? id) => id is null ? null : data.D.Projects.Find(p => p.Id == id);
}
