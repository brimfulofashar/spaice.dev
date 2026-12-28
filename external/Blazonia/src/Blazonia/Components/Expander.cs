using System.Runtime.Versioning;

namespace Blazonia.Components;

/// <summary>
/// Reports collapsing through <see cref="IsExpandedChanged"/> too. The generator binds IsExpanded to the Expanded event
/// only (its rule pairs IsX with an event named X), so <c>@bind-IsExpanded</c> and IsExpandedChanged heard about an
/// Expander opening but never about it closing.
/// </summary>
[RequiresPreviewFeatures]
public partial class Expander
{
    private bool _collapsedHooked;

    protected override void OnParametersSet()
    {
        base.OnParametersSet();
        if (_collapsedHooked)
            return;
        _collapsedHooked = true;
        NativeControl.Collapsed += (_, _) =>
        {
            IsExpanded = false;
            InvokeEventCallback(IsExpandedChanged, (bool?)false);
        };
    }
}
