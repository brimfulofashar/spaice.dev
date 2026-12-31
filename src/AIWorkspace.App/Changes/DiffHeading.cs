namespace AIWorkspace.App.Changes;

/// <summary>
/// What the Diff card's heading shows: what is compared, and the lines added and removed. The heading is drawn from
/// this by the <c>Expander.diff</c> style's template, so each card builds its own controls for it. (A control made once
/// and handed to the card crashed when the card was rebuilt: the new card took it while the old one still showed it.)
/// A binary file has no lines, so its heading shows no counts.
/// </summary>
public sealed record DiffHeading(string Compared, int Added, int Removed, bool Binary = false)
{
    public string Title => $"Diff   ·   {Compared}";
    public string AddedText => Binary ? "" : $"+{Added}";
    public string RemovedText => Binary ? "" : $"−{Removed}";
}
