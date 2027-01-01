using spaice.dev.App.Base;
using Microsoft.AspNetCore.Components;

namespace spaice.dev.App.Frame;

/// <summary>
/// A component of the window with a project of its own, in src/Components. Each project has one, and layout.json says where
/// it shows. It uses the core, and tells other components something only with a message (see <see cref="Frame.Messages"/>).
/// </summary>
public abstract class SpaiceComponent : ComponentBase, IDisposable
{
    private readonly List<Action> _ends = [];

    [Inject] protected Messages Messages { get; set; } = default!;

    [Parameter] public AppData Data { get; set; } = default!;

    /// <summary>What shows in this component's own places, for its <c>ComponentPlace</c>s.</summary>
    [Parameter] public IReadOnlyDictionary<string, List<LayoutNode>> Places { get; set; } = LayoutNode.None;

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
