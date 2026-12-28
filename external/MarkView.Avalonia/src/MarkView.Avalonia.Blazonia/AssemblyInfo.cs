using Blazonia.ComponentGenerator;
using MarkView.Avalonia;

// Blazonia's component generator reads these attributes and writes the Razor components to generated/.
// Regenerate after a change to MarkdownViewer's public properties or events, from the repository root:
//   dotnet run --project ../Blazonia/src/Blazonia.ComponentGenerator -- src/MarkView.Avalonia.Blazonia/MarkView.Avalonia.Blazonia.csproj
// The components land in the Blazonia.Components.MarkView namespace.
[assembly: GenerateComponent(typeof(MarkdownViewer))]
