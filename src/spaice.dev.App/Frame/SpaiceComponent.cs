using spaice.dev.App.Base;
using Microsoft.AspNetCore.Components;

namespace spaice.dev.App.Frame;

/// <summary>
/// What a feature in src/Components shows in the window. A feature has one of these or none, and the layout.json in its folder
/// says where it shows. It tells what others show something only with a message (see <see cref="Frame.Messages"/>).
/// </summary>
public abstract class SpaiceComponent : ComponentBase, IDisposable
{
    private readonly List<Action> _ends = [];

    [Inject] protected Messages Messages { get; set; } = default!;

    [Parameter] public AppData Data { get; set; } = default!;

    /// <summary>What shows in this component's own places, for its <c>ComponentPlace</c>s.</summary>
    [Parameter] public IReadOnlyDictionary<string, List<LayoutNode>> Places { get; set; } = LayoutNode.None;

    /// <summary>Whether the layout has something for one of this component's places.</summary>
    protected bool Has(string place) => Places.TryGetValue(place, out var shown) && shown.Count > 0;

    /// <summary>What the layout tells this component in this place, when it shows in more than one.</summary>
    [Parameter] public IReadOnlyDictionary<string, string> With { get; set; } = LayoutNode.Nothing;

    /// <summary>Acts on a message for as long as this component is there. An error in it is this component's, not the sender's.</summary>
    protected void On(string message, Action<string?> act)
        => _ends.Add(Messages.On(message, about =>
        {
            try
            {
                act(about);
                StateHasChanged();
            }
            catch (Exception e) { _ = DispatchExceptionAsync(e); }
        }));

    public virtual void Dispose()
    {
        foreach (var end in _ends) end();
        GC.SuppressFinalize(this);
    }
}
