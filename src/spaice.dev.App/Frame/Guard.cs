using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace spaice.dev.App.Frame;

/// <summary>Keeps an error in a component to that component: it shows what went wrong there instead, and the rest of the window goes on.</summary>
public sealed class Guard : ErrorBoundaryBase
{
    protected override Task OnErrorAsync(Exception exception)
    {
        System.Diagnostics.Trace.TraceError(exception.ToString());
        return Task.CompletedTask;
    }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        if (CurrentException is { } e) builder.AddContent(0, ErrorContent!(e));
        else builder.AddContent(1, ChildContent);
    }
}
