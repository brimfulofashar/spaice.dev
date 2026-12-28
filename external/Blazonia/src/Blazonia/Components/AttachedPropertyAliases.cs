using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Automation;
using Blazonia.Core;
using AC = Avalonia.Controls;

namespace Blazonia.Components;

/// <summary>
/// Attached properties Razor can set as attributes, as XAML does, that the generator does not register:
/// <list type="bullet">
/// <item><c>ToolTip.Tip="..."</c>. The generator treats Tip as <see cref="AC.ToolTip"/>'s content and registers it as
/// <c>ToolTip.ChildContent</c>, a name no one would guess.</item>
/// <item><c>AutomationProperties.Name="..."</c>, the name screen readers announce, which an icon-only button needs.
/// The generator covers only attached properties declared on controls, and <see cref="AutomationProperties"/> is not one.</item>
/// </list>
/// </summary>
[RequiresPreviewFeatures]
internal static class AttachedPropertyAliases
{
#pragma warning disable CA2255 // the module initializer is the registration hook every attached property uses
    [ModuleInitializer]
    internal static void Register()
    {
        AttachedPropertyRegistry.RegisterAttachedPropertyHandler("ToolTip.Tip", (element, value) =>
        {
            if (value?.Equals(AvaloniaProperty.UnsetValue) == true)
                element.ClearValue(AC.ToolTip.TipProperty);
            else
                AC.ToolTip.SetTip((AC.Control)element, value);
        });
        AttachedPropertyRegistry.RegisterAttachedPropertyHandler("AutomationProperties.Name", (element, value) =>
        {
            if (value?.Equals(AvaloniaProperty.UnsetValue) == true)
                element.ClearValue(AutomationProperties.NameProperty);
            else
                AutomationProperties.SetName((Avalonia.StyledElement)element, value as string);
        });
    }
#pragma warning restore CA2255
}
