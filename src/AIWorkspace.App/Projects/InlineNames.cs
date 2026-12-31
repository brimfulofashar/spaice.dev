using AIWorkspace.App.Base;
using AIWorkspace.App.Features;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Tasks;

namespace AIWorkspace.App.Projects;

/// <summary>The names typed in place: of projects, features and tasks.</summary>
[Part]
public sealed class InlineNames(AppData data, Notices notices, Solutions solutions, TaskBook book, CommandLog log, Navigation go, RepositoryNotes notes,
    Completing completing, SubTasks subTasks, FeatureEdits features, ProjectForms forms)
{
    // ---------- inline names: renamed projects, new and renamed features and tasks ----------

    public void BeginEdit(InlineEdit edit)
    {
        if (edit is { Kind: 't', IsNew: true } && book.Task(edit.Parent) is { } above && completing.SubTaskRefused(above, "adding a sub-task")) return;
        go.Edit = edit;
        forms.PForm = null;
        if (edit is { Kind: 'n', IsNew: true, Parent: { } np }) data.U.Folded.Remove(np);
        if (edit is { Kind: 't', IsNew: true, Parent: { } tp }) data.U.TaskFolded.Remove(tp);
        data.Refresh();
    }

    /// <summary>Why the name being typed can't be used, or null. Feature names follow ChangeGraph's rule.</summary>
    public string? NameProblem(string? value) => go.Edit is { Kind: 'n' } ? Tree.FeatureNameProblem(value) : null;

    public void CommitEdit(string? value)
    {
        var e = go.Edit;
        go.Edit = null;
        var val = (value ?? "").Trim();
        if (e is null || val.Length == 0) { data.Refresh(); return; }

        switch (e)
        {
            case { Kind: 'p' }:
                log.Add("cmd", "/project rename " + val);
                if (solutions.Proj(e.Id) is { } p) p.Name = val;
                break;
            case { Kind: 'n' } when Tree.FeatureNameProblem(val) is { } problem:
                notices.Fail(problem);
                return;
            case { Kind: 'n', IsNew: true }:
                log.Add("cmd", "/feature new " + val);
                features.NewFeature(e.Parent, val);
                return;
            case { Kind: 'n' }:
                log.Add("cmd", "/feature rename " + val);
                features.RenameFeature(e.Id, val);
                return;
            case { Kind: 't', IsNew: true }:
                log.Add("cmd", "/task sub " + val);
                if (subTasks.AddSubTask(e.Parent, val) is null) break;
                return;
            case { Kind: 't' }:
                log.Add("cmd", "/task rename " + val);
                if (book.Task(e.Id) is { } t) notes.RenameTask(t, val);
                break;
        }
        data.Commit();
    }
}
