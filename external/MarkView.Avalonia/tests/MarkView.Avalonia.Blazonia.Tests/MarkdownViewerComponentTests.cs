// Copyright (c) Nicolas Musset
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using Avalonia.Headless.XUnit;
using Blazonia.Controls;
using MarkView.Avalonia.Rendering;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MarkView.Avalonia.Tests.Shared;
using Xunit;
using MarkdownViewerComponent = Blazonia.Components.MarkView.MarkdownViewer;

namespace MarkView.Avalonia.Blazonia.Tests;

public class MarkdownViewerComponentTests
{
    [AvaloniaFact]
    public async Task Component_creates_a_viewer_with_its_parameters()
    {
        var host = new BlazoniaControl<ViewerHost>();

        var viewer = await GetViewerAsync(host);
        Assert.Equal("# Hello", viewer.Markdown);
        Assert.True(viewer.ShowCodeBlockLineNumbers);
        Assert.Equal(3, viewer.MaxLines);
    }

    [AvaloniaFact]
    public async Task Changed_parameter_updates_the_viewer()
    {
        var host = new BlazoniaControl<ViewerHost>();
        var viewer = await GetViewerAsync(host);

        await ViewerHost.Current!.SetTextAsync("Updated *text*");

        Assert.Equal("Updated *text*", viewer.Markdown);
        Assert.Same(viewer, host.Content);
    }

    [AvaloniaFact]
    public async Task Viewer_events_reach_the_component_callbacks()
    {
        var host = new BlazoniaControl<ViewerHost>();
        var viewer = await GetViewerAsync(host);

        viewer.RaiseEvent(new LinkClickedEventArgs("https://example.com/") { RoutedEvent = MarkdownViewer.LinkClickedEvent });
        viewer.RaiseEvent(new TaskToggledEventArgs(true, 0, 3, 2) { RoutedEvent = MarkdownViewer.TaskToggledEvent });

        await AsyncTestHelpers.WaitUntilAsync(() => ViewerHost.Current!.ClickedUrl is not null && ViewerHost.Current.ToggledLine is not null);
        Assert.Equal("https://example.com/", ViewerHost.Current!.ClickedUrl);
        Assert.Equal(2, ViewerHost.Current.ToggledLine);
    }

    private static async Task<MarkdownViewer> GetViewerAsync(BlazoniaControl<ViewerHost> host)
    {
        await AsyncTestHelpers.WaitUntilAsync(() => host.Content is MarkdownViewer);
        return (MarkdownViewer)host.Content!;
    }

    /// <summary>A component that renders one viewer component, as a Razor page with a single &lt;MarkdownViewer&gt; would.</summary>
    public sealed class ViewerHost : ComponentBase
    {
        public static ViewerHost? Current { get; private set; }

        private string _text = "# Hello";

        public string? ClickedUrl { get; private set; }

        public int? ToggledLine { get; private set; }

        protected override void OnInitialized() => Current = this;

        public Task SetTextAsync(string text) => InvokeAsync(() =>
        {
            _text = text;
            StateHasChanged();
        });

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MarkdownViewerComponent>(0);
            builder.AddAttribute(1, nameof(MarkdownViewerComponent.Markdown), _text);
            builder.AddAttribute(2, nameof(MarkdownViewerComponent.ShowCodeBlockLineNumbers), (bool?)true);
            builder.AddAttribute(3, nameof(MarkdownViewerComponent.MaxLines), (int?)3);
            builder.AddAttribute(4, nameof(MarkdownViewerComponent.OnLinkClicked),
                EventCallback.Factory.Create<LinkClickedEventArgs>(this, e => ClickedUrl = e.Url));
            builder.AddAttribute(5, nameof(MarkdownViewerComponent.OnTaskToggled),
                EventCallback.Factory.Create<TaskToggledEventArgs>(this, e => ToggledLine = e.Line));
            builder.CloseComponent();
        }
    }
}
