namespace AIWorkspace.App.Base;

/// <summary>A message for the bar under the top bar: what went wrong, with something to do about it when there is.</summary>
/// <summary>What the bar under the top bar says: a problem, or (<paramref name="Good"/>) how something went.</summary>
public sealed record Problem(string Text, string? ActionLabel = null, Action? Action = null, bool Good = false);

/// <summary>A question that needs a yes before something is done that can't be undone.</summary>
/// <param name="Verb">The yes button's word: "Delete", "Remove", "Discard" or "Create".</param>
public sealed record Confirmation(string Title, string Text, Action Yes, string Verb);

/// <summary>What the user is told in the bar under the top bar, what they are asked before something can't be undone, and what slow thing the app is doing.</summary>
[Part]
public sealed class Notices(AppData data)
{
    /// <summary>What went wrong last, until the user dismisses it.</summary>
    public Problem? Problem { get; set; }

    public void Fail(string text, string? actionLabel = null, Action? action = null)
    {
        Problem = new Problem(text, actionLabel, action);
        data.Commit();
    }

    public void DismissProblem()
    {
        Problem = null;
        data.Refresh();
    }

    /// <summary>Runs the problem's action, then dismisses it.</summary>
    public void SolveProblem()
    {
        var p = Problem;
        Problem = null;
        p?.Action?.Invoke();
        data.Refresh();
    }

    public Confirmation? Confirm { get; private set; }

    // ---------- yes-or-no questions ----------

    public void Ask(string title, string text, Action yes, string verb = "Delete")
    {
        Confirm = new Confirmation(title, text, yes, verb);
        data.Refresh();
    }

    public void Answer(bool yes)
    {
        var c = Confirm;
        Confirm = null;
        if (yes) c?.Yes();
        else data.Refresh();
    }

    /// <summary>Something slow the app is doing, such as cloning or pushing, shown in the top bar.</summary>
    public string? Busy { get; set; }

    /// <summary>Runs slow work off the UI thread, then <paramref name="done"/> on it; a failure is shown as a problem.</summary>
    public async void Background<T>(Func<T> work, Action<T> done)
    {
        try
        {
            var value = await Task.Run(work);
            done(value);
        }
        catch (Exception ex)
        {
            Busy = null;
            Fail(ex.Message);
        }
    }
}
