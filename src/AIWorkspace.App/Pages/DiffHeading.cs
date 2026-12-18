namespace AIWorkspace.App.Pages;

/// <summary>
/// What the Diff card's heading shows: what is compared, and the lines added and removed. The heading is drawn from
/// this by the <c>Expander.diff</c> style's template, so each card builds its own controls for it. (A control made once
/// and handed to the card crashed when the card was rebuilt: the new card took it while the old one still showed it.)
/// </summary>
public sealed record DiffHeading(string Compared, int Added, int Removed)
{
    public string Title => $"Diff   ·   {Compared}";
    public string AddedText => $"+{Added}";
    public string RemovedText => $"−{Removed}";
}
