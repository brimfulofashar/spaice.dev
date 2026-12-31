namespace AIWorkspace.App.Base;

/// <summary>Removes the app's own folders in the background, one after the other.</summary>
[Part]
public sealed class Tidier
{
    // ---------- removing it ----------

    /// <summary>The folders being removed: done when none is.</summary>
    public Task Tidying { get; private set; } = Task.CompletedTask;

    /// <summary>Removes something of the app's own in the background, one after the other, once these have ended.</summary>
    public void Tidies(Action remove, params IEnumerable<Task> after) => Tidying = Then(Task.WhenAll([Tidying, .. after]), remove);

    private static async Task Then(Task before, Action action)
    {
        await before.ConfigureAwait(false);
        await Task.Run(() =>
        {
            try { action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a program uses it: it goes the next time the app starts */ }
        }).ConfigureAwait(false);
    }
}
