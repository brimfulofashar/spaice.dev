using AIWorkspace.App.Base;

namespace AIWorkspace.App.Frame;

/// <summary>Has names that are typed in place, in a tree.</summary>
public interface INames : IHook
{
    /// <summary>What it names: 'n' for features, 't' for tasks.</summary>
    char Kind { get; }

    /// <summary>A name is about to be typed. Returns false, and says why, when it can't be now.</summary>
    bool Begins(InlineEdit edit);

    /// <summary>Why a name can't be used, or null.</summary>
    string? Problem(string? name) => null;

    void Name(InlineEdit edit, string name);
}

/// <summary>A name being typed in place: of a new or renamed feature or task.</summary>
[Part]
public sealed class InlineNames(AppData data, Notices notices, Navigation go, Hooks hooks)
{
    private INames Of(InlineEdit edit) => hooks.Of<INames>().First(x => x.Kind == edit.Kind);

    public void BeginEdit(InlineEdit edit)
    {
        if (!Of(edit).Begins(edit)) return;
        go.Edit = edit;
        data.Refresh();
    }

    /// <summary>Why the name being typed can't be used, or null.</summary>
    public string? NameProblem(string? value) => go.Edit is { } edit ? Of(edit).Problem(value) : null;

    public void CommitEdit(string? value)
    {
        var edit = go.Edit;
        go.Edit = null;
        var name = (value ?? "").Trim();
        if (edit is null || name.Length == 0) data.Refresh();
        else if (Of(edit).Problem(name) is { } problem) notices.Fail(problem);
        else Of(edit).Name(edit, name);
    }
}
