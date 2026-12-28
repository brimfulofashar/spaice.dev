# MarkView.Avalonia.Blazonia

[Blazonia](https://github.com/Blazonia/Blazonia) components for [MarkView.Avalonia](https://www.nuget.org/packages/MarkView.Avalonia), so a `MarkdownViewer` can be written in Razor (`.razor`) markup.

## Usage

```razor
@using Blazonia.Components.MarkView

<MarkdownViewer Markdown="@_text"
                ShowCodeBlockCopyButton="true"
                OnLinkClicked="@(e => Console.WriteLine(e.Url))" />

@code {
    string _text = "# Hello\n\nRendered by **MarkView**.";
}
```

Every public property and event of `MarkdownViewer` is a component parameter (events take an `On` prefix). Include the viewer's theme as usual, in `App.axaml`:

```xml
<StyleInclude Source="avares://MarkView.Avalonia/Themes/MarkdownTheme.axaml" />
```

Extensions (`UseSyntaxHighlighting()`, `UseMermaid()`, …) are registered once with `MarkdownViewerDefaults.Extensions`, or per viewer through the component's `NativeControl`.

## Building

Blazonia for Avalonia 12 is not on NuGet yet, so this project builds against a Blazonia source tree: by default a clone next to this repository (`../Blazonia`), otherwise pass `-p:BlazoniaProject=<path to Blazonia.csproj>`.

The components in `generated/` come from Blazonia's component generator. Regenerate them after a change to `MarkdownViewer`'s public API, from the repository root:

```bash
dotnet run --project ../Blazonia/src/Blazonia.ComponentGenerator -- src/MarkView.Avalonia.Blazonia/MarkView.Avalonia.Blazonia.csproj
```
