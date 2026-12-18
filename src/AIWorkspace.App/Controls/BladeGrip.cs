using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace AIWorkspace.App.Controls;

/// <summary>
/// The handle on a blade's right edge that resizes it. Dragging sets <see cref="TargetWidth"/> to the width the blade
/// had when the drag began plus how far the pointer has moved across the window, so a blade that lays out late never
/// makes the handle jump. With the keyboard, Left and Right change the width by 16 px (Shift: 64 px).
/// </summary>
public class BladeGrip : Control
{
    public static readonly StyledProperty<double> TargetWidthProperty =
        AvaloniaProperty.Register<BladeGrip, double>(nameof(TargetWidth), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> MinTargetWidthProperty =
        AvaloniaProperty.Register<BladeGrip, double>(nameof(MinTargetWidth), 120);

    public static readonly StyledProperty<double> MaxTargetWidthProperty =
        AvaloniaProperty.Register<BladeGrip, double>(nameof(MaxTargetWidth), 2000);

    public static readonly StyledProperty<bool> IsDraggingProperty =
        AvaloniaProperty.Register<BladeGrip, bool>(nameof(IsDragging));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<BladeGrip, IBrush?>(nameof(Foreground), Brushes.Gray);

    private Point? _start;
    private double _startWidth;

    static BladeGrip()
    {
        FocusableProperty.OverrideDefaultValue<BladeGrip>(true);
        CursorProperty.OverrideDefaultValue<BladeGrip>(new Cursor(StandardCursorType.SizeWestEast));
        AffectsRender<BladeGrip>(IsDraggingProperty, ForegroundProperty);
        AutomationProperties.NameProperty.OverrideDefaultValue<BladeGrip>("Resize");
    }

    /// <summary>The width the handle gives its blade.</summary>
    public double TargetWidth { get => GetValue(TargetWidthProperty); set => SetValue(TargetWidthProperty, value); }

    public double MinTargetWidth { get => GetValue(MinTargetWidthProperty); set => SetValue(MinTargetWidthProperty, value); }

    public double MaxTargetWidth { get => GetValue(MaxTargetWidthProperty); set => SetValue(MaxTargetWidthProperty, value); }

    /// <summary>True while the pointer drags the handle; false again when it lets go, which is when to save the width.</summary>
    public bool IsDragging { get => GetValue(IsDraggingProperty); private set => SetValue(IsDraggingProperty, value); }

    /// <summary>The line drawn while the handle is pointed at, focused or dragged.</summary>
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <summary>The width changed, by a drag or a key.</summary>
    public event EventHandler<AvaloniaPropertyChangedEventArgs>? TargetWidthChanged;

    /// <summary>A drag began or ended.</summary>
    public event EventHandler<AvaloniaPropertyChangedEventArgs>? IsDraggingChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TargetWidthProperty)
            TargetWidthChanged?.Invoke(this, change);
        else if (change.Property == IsDraggingProperty)
            IsDraggingChanged?.Invoke(this, change);
    }

    private double Clamp(double width) => Math.Clamp(width, MinTargetWidth, Math.Max(MinTargetWidth, MaxTargetWidth));

    private Visual Frame => (Visual?)TopLevel.GetTopLevel(this) ?? this;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _start = e.GetPosition(Frame);
        _startWidth = TargetWidth;
        e.Pointer.Capture(this);
        IsDragging = true;
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_start is not { } start)
            return;
        SetCurrentValue(TargetWidthProperty, Math.Round(Clamp(_startWidth + e.GetPosition(Frame).X - start.X)));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_start is null)
            return;
        e.Pointer.Capture(null);
        End();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        End();
    }

    private void End()
    {
        _start = null;
        IsDragging = false;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 64 : 16;
        var delta = e.Key switch { Key.Left => -step, Key.Right => step, _ => 0 };
        if (delta == 0)
            return;
        SetCurrentValue(TargetWidthProperty, Clamp(TargetWidth + delta));
        e.Handled = true;
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); InvalidateVisual(); }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); InvalidateVisual(); }

    protected override void OnGotFocus(FocusChangedEventArgs e) { base.OnGotFocus(e); InvalidateVisual(); }

    protected override void OnLostFocus(FocusChangedEventArgs e) { base.OnLostFocus(e); InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        // The whole strip takes the pointer; the line shows only when it matters.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (!(IsDragging || IsPointerOver || IsFocused) || Foreground is null)
            return;
        var x = Math.Floor(Bounds.Width / 2) - 1;
        context.FillRectangle(Foreground, new Rect(x, 0, 2, Bounds.Height));
    }
}
