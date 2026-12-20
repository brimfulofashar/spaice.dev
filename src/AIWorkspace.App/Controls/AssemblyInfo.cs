using AIWorkspace.App.Controls;
using Blazonia.ComponentGenerator;

// Blazonia's component generator reads these attributes and writes the Razor components to generated/.
// Regenerate after a change to a control's public properties or events, from the workspace root:
//   dotnet run --project external/Blazonia/src/Blazonia.ComponentGenerator -- src/AIWorkspace.App/AIWorkspace.App.csproj
[assembly: GenerateComponent(typeof(RangeSlider))]
[assembly: GenerateComponent(typeof(BladeGrip))]
[assembly: GenerateComponent(typeof(FillWidth))]
