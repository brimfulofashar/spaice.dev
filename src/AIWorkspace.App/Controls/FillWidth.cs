using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace AIWorkspace.App.Controls;

/// <summary>
/// Holds the last blade of the row and gives it the width the blades before it leave in the row's scroller, at least
/// its <see cref="Layoutable.MinWidth"/>. The scroller measures the row with unlimited width, so without this the
/// Changes blade would ask for as much as its longest diff line and the row would scroll when it needn't. The blade is
/// measured at the width it will get, so what wraps in it (History's versions, the action buttons) is as tall as it
/// should be.
/// </summary>
public class FillWidth : Decorator
{
    ScrollViewer? _scroller;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _scroller = this.FindAncestorOfType<ScrollViewer>();
        if (_scroller is not null) _scroller.PropertyChanged += ScrollerChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_scroller is not null) _scroller.PropertyChanged -= ScrollerChanged;
        _scroller = null;
        base.OnDetachedFromVisualTree(e);
    }

    // The window, the pinned chat or a folded blade changed the room there is: measure again.
    void ScrollerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty) InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? Room() : availableSize.Width;
        if (Child is not { } child) return new Size(width, 0);
        child.Measure(new Size(width, availableSize.Height));
        return new Size(width, child.DesiredSize.Height);
    }

    /// <summary>What the scroller shows less the blades before this one: they are measured first, in the row's order.</summary>
    double Room()
    {
        var viewport = _scroller?.Viewport.Width ?? 0;
        var before = 0.0;
        if (Parent is Panel row)
            foreach (var c in row.Children)
            {
                if (c == this) break;
                before += c.DesiredSize.Width;
            }
        return Math.Max(MinWidth, viewport - before);
    }
}
