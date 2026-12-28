using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace AIWorkspace.App.Controls;

/// <summary>
/// A slider with two thumbs that picks a range: <see cref="LowerValue"/> to <see cref="UpperValue"/>,
/// between <see cref="Minimum"/> and <see cref="Maximum"/>. The thumbs can't pass each other.
/// Drag a thumb, click the track to move the nearer thumb there, or use the keyboard on a focused thumb:
/// arrows move it by one step, Page Up / Page Down by a tenth of the range, Home / End to the limit.
/// </summary>
/// <remarks>
/// <see cref="Control.Background"/> colours the track, <see cref="Foreground"/> the chosen range and the thumbs.
/// Style the thumbs with <c>RangeSlider /template/</c>-free selectors such as <c>RangeSlider Thumb.lower</c>.
/// </remarks>
public class RangeSlider : Control
{
    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<RangeSlider, double>(nameof(Minimum));

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<RangeSlider, double>(nameof(Maximum), 100);

    public static readonly StyledProperty<double> LowerValueProperty =
        AvaloniaProperty.Register<RangeSlider, double>(nameof(LowerValue), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> UpperValueProperty =
        AvaloniaProperty.Register<RangeSlider, double>(nameof(UpperValue), 100, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> TickFrequencyProperty =
        AvaloniaProperty.Register<RangeSlider, double>(nameof(TickFrequency));

    public static readonly StyledProperty<bool> IsSnapToTickEnabledProperty =
        AvaloniaProperty.Register<RangeSlider, bool>(nameof(IsSnapToTickEnabled));

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        Border.BackgroundProperty.AddOwner<RangeSlider>();

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        Avalonia.Controls.Documents.TextElement.ForegroundProperty.AddOwner<RangeSlider>();

    public static readonly StyledProperty<double> ThumbSizeProperty =
        AvaloniaProperty.Register<RangeSlider, double>(nameof(ThumbSize), 16);

    public static readonly StyledProperty<double> TrackThicknessProperty =
        AvaloniaProperty.Register<RangeSlider, double>(nameof(TrackThickness), 4);

    private readonly Border _track = new() { IsHitTestVisible = false };
    private readonly Border _range = new() { IsHitTestVisible = false };
    private readonly Thumb _lower = MakeThumb("lower", "From");
    private readonly Thumb _upper = MakeThumb("upper", "To");
    /// <summary>The thumb being dragged, and where in it the pointer took hold.</summary>
    private Thumb? _dragging;
    private double _grabX;

    static RangeSlider()
    {
        AffectsArrange<RangeSlider>(MinimumProperty, MaximumProperty, LowerValueProperty, UpperValueProperty, ThumbSizeProperty, TrackThicknessProperty);
        AffectsMeasure<RangeSlider>(ThumbSizeProperty);
        FocusableProperty.OverrideDefaultValue<RangeSlider>(false);
    }

    public RangeSlider()
    {
        _track.Bind(Border.BackgroundProperty, this.GetObservable(BackgroundProperty));
        _range.Bind(Border.BackgroundProperty, this.GetObservable(ForegroundProperty));
        foreach (var part in new Control[] { _track, _range, _lower, _upper })
        {
            LogicalChildren.Add(part);
            VisualChildren.Add(part);
        }

        Hook(_lower, isLower: true);
        Hook(_upper, isLower: false);
    }

    /// <summary>The lowest value the range can start at.</summary>
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }

    /// <summary>The highest value the range can end at.</summary>
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }

    /// <summary>The start of the range.</summary>
    public double LowerValue { get => GetValue(LowerValueProperty); set => SetValue(LowerValueProperty, value); }

    /// <summary>The end of the range.</summary>
    public double UpperValue { get => GetValue(UpperValueProperty); set => SetValue(UpperValueProperty, value); }

    /// <summary>The step the keyboard moves a thumb by, and the one values snap to with <see cref="IsSnapToTickEnabled"/>.</summary>
    public double TickFrequency { get => GetValue(TickFrequencyProperty); set => SetValue(TickFrequencyProperty, value); }

    /// <summary>Whether values snap to multiples of <see cref="TickFrequency"/> from <see cref="Minimum"/>.</summary>
    public bool IsSnapToTickEnabled { get => GetValue(IsSnapToTickEnabledProperty); set => SetValue(IsSnapToTickEnabledProperty, value); }

    /// <summary>The track's colour.</summary>
    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }

    /// <summary>The colour of the chosen range and of the thumbs.</summary>
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    /// <summary>The thumbs' diameter.</summary>
    public double ThumbSize { get => GetValue(ThumbSizeProperty); set => SetValue(ThumbSizeProperty, value); }

    /// <summary>The track's height.</summary>
    public double TrackThickness { get => GetValue(TrackThicknessProperty); set => SetValue(TrackThicknessProperty, value); }

    /// <summary>The start of the range changed.</summary>
    public event EventHandler<AvaloniaPropertyChangedEventArgs>? LowerValueChanged;

    /// <summary>The end of the range changed.</summary>
    public event EventHandler<AvaloniaPropertyChangedEventArgs>? UpperValueChanged;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LowerValueProperty)
            LowerValueChanged?.Invoke(this, change);
        else if (change.Property == UpperValueProperty)
            UpperValueChanged?.Invoke(this, change);
    }

    /// <summary>The thumb for <see cref="LowerValue"/>.</summary>
    public Thumb LowerThumb => _lower;

    /// <summary>The thumb for <see cref="UpperValue"/>.</summary>
    public Thumb UpperThumb => _upper;

    private static Thumb MakeThumb(string cls, string name)
    {
        var thumb = new Thumb
        {
            Focusable = true,
            Cursor = new Cursor(StandardCursorType.Hand),
            // Themes give Thumb a look only inside their own sliders and scroll bars: draw it as a round knob.
            Template = new FuncControlTemplate<Thumb>((t, _) => new Border
            {
                [!Border.BackgroundProperty] = t[!TemplatedControl.BackgroundProperty],
                [!Border.BorderBrushProperty] = t[!TemplatedControl.BorderBrushProperty],
                [!Border.BorderThicknessProperty] = t[!TemplatedControl.BorderThicknessProperty],
                [!Border.CornerRadiusProperty] = t[!TemplatedControl.CornerRadiusProperty],
            }),
        };
        thumb.Classes.Add(cls);
        AutomationProperties.SetName(thumb, name);
        return thumb;
    }

    private void Hook(Thumb thumb, bool isLower)
    {
        thumb.Bind(TemplatedControl.BackgroundProperty, this.GetObservable(ForegroundProperty));
        // A drag follows the pointer's place on the track, not Thumb.DragDelta: that reports the pointer's offset from
        // where it pressed the thumb, which shrinks again each time the thumb catches up (or jumps to a tick), so
        // adding those offsets up overshoots and makes the thumb jitter.
        thumb.DragStarted += (_, e) =>
        {
            _dragging = thumb;
            _grabX = e.Vector.X;
            Raise(thumb);
            thumb.Focus();
        };
        thumb.DragCompleted += (_, _) => _dragging = null;
        thumb.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_dragging != thumb || Usable <= 0)
                return;
            var left = e.GetPosition(this).X - _grabX;
            Move(isLower, Minimum + Math.Clamp(left / Usable, 0, 1) * (Maximum - Minimum));
        }, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
        thumb.KeyDown += (_, e) =>
        {
            var step = TickFrequency > 0 ? TickFrequency : (Maximum - Minimum) / 100;
            var page = Math.Max(step, (Maximum - Minimum) / 10);
            var value = isLower ? LowerValue : UpperValue;
            double? target = e.Key switch
            {
                Key.Left or Key.Down => value - step,
                Key.Right or Key.Up => value + step,
                Key.PageDown => value - page,
                Key.PageUp => value + page,
                Key.Home => Minimum,
                Key.End => Maximum,
                _ => null,
            };
            if (target is { } t)
            {
                Move(isLower, t);
                e.Handled = true;
            }
        };
    }

    /// <summary>Moves one end of the range, snapped and kept within the limits and the other end.</summary>
    private void Move(bool isLower, double value)
    {
        value = Snap(value);
        if (isLower)
            SetCurrentValue(LowerValueProperty, Math.Clamp(value, Minimum, Math.Max(Minimum, UpperValue)));
        else
            SetCurrentValue(UpperValueProperty, Math.Clamp(value, Math.Min(Maximum, LowerValue), Maximum));
    }

    private double Snap(double value)
    {
        if (!IsSnapToTickEnabled || TickFrequency <= 0)
            return value;
        return Minimum + Math.Round((value - Minimum) / TickFrequency) * TickFrequency;
    }

    private void Raise(Thumb thumb)
    {
        _lower.ZIndex = thumb == _lower ? 1 : 0;
        _upper.ZIndex = thumb == _upper ? 1 : 0;
    }

    private double Usable => Math.Max(0, Bounds.Width - ThumbSize);

    private double X(double value)
    {
        var span = Maximum - Minimum;
        return span <= 0 ? 0 : Math.Clamp((value - Minimum) / span, 0, 1) * Usable;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Usable <= 0)
            return;

        // A click on the track moves the nearer thumb to it.
        var x = e.GetPosition(this).X - ThumbSize / 2;
        var value = Minimum + Math.Clamp(x / Usable, 0, 1) * (Maximum - Minimum);
        var lower = Math.Abs(value - LowerValue) < Math.Abs(value - UpperValue)
            || (value < LowerValue && LowerValue == UpperValue);
        Move(lower, value);
        var thumb = lower ? _lower : _upper;
        Raise(thumb);
        thumb.Focus();
        e.Handled = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(ThumbSize, ThumbSize);
        foreach (var part in new Control[] { _track, _range, _lower, _upper })
            part.Measure(size);
        var width = double.IsInfinity(availableSize.Width) ? ThumbSize * 6 : availableSize.Width;
        return new Size(width, ThumbSize + 4);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = ThumbSize;
        var half = size / 2;
        var middle = finalSize.Height / 2;
        var usable = Math.Max(0, finalSize.Width - size);
        var span = Maximum - Minimum;
        double At(double v) => span <= 0 ? 0 : Math.Clamp((v - Minimum) / span, 0, 1) * usable;

        var low = At(Math.Min(LowerValue, UpperValue));
        var high = At(Math.Max(LowerValue, UpperValue));
        var thickness = TrackThickness;
        _track.CornerRadius = new CornerRadius(thickness / 2);
        _range.CornerRadius = new CornerRadius(thickness / 2);
        _track.Arrange(new Rect(half, middle - thickness / 2, usable, thickness));
        _range.Arrange(new Rect(half + low, middle - thickness / 2, high - low, thickness));
        _lower.Arrange(new Rect(low, middle - half, size, size));
        _upper.Arrange(new Rect(high, middle - half, size, size));

        // When the thumbs meet at an end, the one that can still move is on top.
        if (LowerValue >= UpperValue)
        {
            if (UpperValue >= Maximum) Raise(_lower);
            else if (LowerValue <= Minimum) Raise(_upper);
        }
        return finalSize;
    }
}
