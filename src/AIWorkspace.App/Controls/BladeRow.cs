using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace AIWorkspace.App.Controls;

/// <summary>
/// The row of blades, side by side in a horizontal scroller. Each is as wide as it asks to be, but for the one at
/// <see cref="FillIndex"/>: it gets the width the others leave of what the scroller shows, at least
/// <see cref="FillMinWidth"/>, and the row scrolls when that isn't enough. The scroller measures the row with unlimited
/// width, so without this the Changes blade would ask for as much as its longest diff line. The filling blade is
/// measured at the width it will get, so what wraps in it is as tall as it should be. Outside a scroller, it fills the
/// width the row is given: the window holds the chat and the other blades this way.
/// </summary>
public class BladeRow : Panel
{
    public static readonly StyledProperty<int> FillIndexProperty =
        AvaloniaProperty.Register<BladeRow, int>(nameof(FillIndex), -1);

    public static readonly StyledProperty<double> FillMinWidthProperty =
        AvaloniaProperty.Register<BladeRow, double>(nameof(FillMinWidth));

    ScrollViewer? _scroller;

    static BladeRow() => AffectsMeasure<BladeRow>(FillIndexProperty, FillMinWidthProperty);

    /// <summary>Which blade fills the row, counted from 0; -1 for none.</summary>
    public int FillIndex { get => GetValue(FillIndexProperty); set => SetValue(FillIndexProperty, value); }

    /// <summary>The least width the filling blade gets.</summary>
    public double FillMinWidth { get => GetValue(FillMinWidthProperty); set => SetValue(FillMinWidthProperty, value); }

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

    // The window or the pinned chat changed the room there is: measure again.
    void ScrollerChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ScrollViewer.ViewportProperty) InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        Control? fills = null;
        for (var i = 0; i < Children.Count; i++)
        {
            var child = Children[i];
            if (i == FillIndex) { fills = child; continue; }
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            width += child.DesiredSize.Width;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        if (fills is null) return new Size(width, height);
        var room = double.IsInfinity(availableSize.Width) ? _scroller?.Viewport.Width ?? 0 : availableSize.Width;
        var rest = Math.Max(FillMinWidth, room - width);
        fills.Measure(new Size(rest, availableSize.Height));
        return new Size(width + rest, Math.Max(height, fills.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var others = 0.0;
        for (var i = 0; i < Children.Count; i++)
            if (i != FillIndex) others += Children[i].DesiredSize.Width;
        var x = 0.0;
        for (var i = 0; i < Children.Count; i++)
        {
            var w = i == FillIndex ? Math.Max(FillMinWidth, finalSize.Width - others) : Children[i].DesiredSize.Width;
            Children[i].Arrange(new Rect(x, 0, w, finalSize.Height));
            x += w;
        }
        return finalSize;
    }
}
