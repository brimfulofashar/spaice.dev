using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Checks;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.App.Tasks;

namespace spaice.dev.App.Projects;

/// <summary>
/// Suggests what to build and test a project with, from its files (<see cref="FoundCommands"/>): in the project dialog, for a
/// project just added, and for /project check found. They only become the project's commands; what runs them is the user.
/// </summary>
[Part]
public sealed class CommandFinder(AppData data, TaskBook book, TaskFolders folders, FeatureChecks checks, CommandLog log)
{
    /// <summary>What was looked for last, for those who wait for it.</summary>
    public Task Finding { get; private set; } = Task.CompletedTask;

    /// <summary>Looks in the folder the dialog is to open, and fills in what it finds unless the user has written something else there.</summary>
    /// <param name="typed">Whether the folder is being typed: it is looked in once that has stopped.</param>
    public void Suggest(ProjectForm form, string folder, bool typed = false) => Finding = Fill(form, () => FoundCommands.In(folder), typed);

    /// <summary>The same for the settings of a project that is there.</summary>
    public void Suggest(ProjectForm form, Project p) => Finding = Fill(form, LookIn(p), typed: false);

    private async Task Fill(ProjectForm form, Func<List<string>> look, bool typed)
    {
        var (named, turn) = (form.Folder, ++form.Looks);
        if (typed) await Task.Delay(400);
        if (turn != form.Looks) return;
        var found = string.Join('\n', await Task.Run(look));
        if (turn != form.Looks || form.Folder != named || form.Step != "details" || !form.ChecksAsFound || form.Found == found) return;
        form.Checks = form.Found = found;
        data.Refresh();
    }

    /// <summary>Gives a project just added what its files say, when nothing was chosen for it, and tells so.</summary>
    public void GiveTo(Project p) => Finding = Give(p);

    private async Task Give(Project p)
    {
        if (BuildsWith.Commands(p).Count > 0) return;
        var found = await Task.Run(() => FoundCommands.In(p.Folder));
        if (found.Count == 0 || !data.D.Projects.Contains(p) || BuildsWith.Commands(p).Count > 0) return;
        checks.SetChecks(p, found);
        log.Out($"spaice builds and tests {p.Name} with {string.Join(", ", found)}, going by its files. Nothing runs until you ask. Change them in the project's settings, or with /project check.");
        data.Commit();
    }

    /// <summary>What a project's files say, in its folder or, when there is nothing there yet, in that of the picked task.</summary>
    public Task<List<string>> Of(Project p) => Task.Run(LookIn(p));

    private Func<List<string>> LookIn(Project p)
    {
        var task = book.Task(data.U.Task) is { } t && t.Project == p.Id ? folders.WorkFolder(t) : p.Folder;
        return () => FoundCommands.In(p.Folder) is { Count: > 0 } found ? found : FoundCommands.In(task);
    }
}
