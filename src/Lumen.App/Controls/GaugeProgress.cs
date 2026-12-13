using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Lumen.App.Motion;
using Lumen.App.Services;

namespace Lumen.App.Controls;

/// <summary>
/// Gauge's progress bar (COMPONENTS.md "Progress"): a 4px track on bg-4 with an accent fill. Determinate, the fill
/// eases to the value over motion-base. Indeterminate, a 30% segment loops across the track every
/// indeterminate-cycle, the only endless animation Gauge allows; under reduced motion it rests, full width at 30%.
/// It always sits beside a written label, which the host provides. Bind <see cref="IsActive"/> to the work: the bar
/// appears only after loading-delay and then stays at least loading-min (<see cref="LoadingGate"/>).
/// </summary>
public sealed class GaugeProgress : Control
{
    public static readonly StyledProperty<bool> IsIndeterminateProperty =
        AvaloniaProperty.Register<GaugeProgress, bool>(nameof(IsIndeterminate), defaultValue: true);

    /// <summary>0 to 1, when the work can be counted.</summary>
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<GaugeProgress, double>(nameof(Value));

    /// <summary>Whether the work is running. The bar follows it with the loading delay and minimum.</summary>
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<GaugeProgress, bool>(nameof(IsActive));

    public static readonly StyledProperty<IBrush?> TrackProperty =
        AvaloniaProperty.Register<GaugeProgress, IBrush?>(nameof(Track));

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<GaugeProgress, IBrush?>(nameof(Fill));

    private readonly DispatcherTimer _timer = new() { Interval = Timings.FrameInterval };
    private readonly LoadingGate _gate = new(App.Time);
    private DateTime _started;
    private double _shown;

    static GaugeProgress()
    {
        AffectsRender<GaugeProgress>(IsIndeterminateProperty, ValueProperty, TrackProperty, FillProperty);
        HeightProperty.OverrideDefaultValue<GaugeProgress>(4);
    }

    public GaugeProgress()
    {
        _timer.Tick += (_, _) => InvalidateVisual();
        IsVisible = false;
        _gate.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LoadingGate.IsShown))
            {
                IsVisible = _gate.IsShown;
            }
        };
        Transitions = [new DoubleTransition { Property = ShownValueProperty, Duration = GaugeMotion.Base, Easing = GaugeMotion.EaseStandard }];
    }

    public bool IsIndeterminate
    {
        get => GetValue(IsIndeterminateProperty);
        set => SetValue(IsIndeterminateProperty, value);
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>The value as drawn: eased towards <see cref="Value"/> over motion-base (progress role).</summary>
    private static readonly StyledProperty<double> ShownValueProperty =
        AvaloniaProperty.Register<GaugeProgress, double>("ShownValue");

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ValueProperty)
        {
            SetValue(ShownValueProperty, Math.Clamp(Value, 0, 1));
        }
        else if (change.Property == ShownValueProperty)
        {
            _shown = change.GetNewValue<double>();
            InvalidateVisual();
        }
        else if (change.Property == IsActiveProperty)
        {
            _gate.IsBusy = IsActive;
        }
        else if (change.Property == IsIndeterminateProperty || change.Property == IsVisibleProperty)
        {
            UpdateTimer();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _started = App.Time.GetUtcNow().UtcDateTime;
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
    }

    private void UpdateTimer()
    {
        bool animate = IsIndeterminate && IsVisible && VisualRoot is not null && !App.Motion.ReducedMotion;
        if (animate && !_timer.IsEnabled)
        {
            _timer.Start();
        }
        else if (!animate)
        {
            _timer.Stop();
        }
    }

    public override void Render(DrawingContext context)
    {
        Rect bounds = new(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        IBrush track = Track ?? Resource("Gauge.Bg4");
        IBrush fill = Fill ?? Resource("Gauge.Accent");
        double radius = bounds.Height / 2;
        context.DrawRectangle(track, null, bounds, radius, radius);
        using (context.PushClip(new RoundedRect(bounds, radius)))
        {
            context.DrawRectangle(fill, null, Segment(bounds), radius, radius);
        }
    }

    /// <summary>The filled part: the value, or the moving 30% segment (−100% to 340% of its own width).</summary>
    private Rect Segment(Rect bounds)
    {
        if (!IsIndeterminate)
        {
            return new Rect(0, 0, bounds.Width * _shown, bounds.Height);
        }

        double width = bounds.Width * 0.3;
        if (App.Motion.ReducedMotion)
        {
            return new Rect(0, 0, width, bounds.Height);
        }

        double cycle = GaugeMotion.IndeterminateCycle.TotalMilliseconds;
        double t = ((App.Time.GetUtcNow().UtcDateTime - _started).TotalMilliseconds % cycle) / cycle;
        double x = width * (-1 + (4.4 * t));
        return new Rect(x, 0, width, bounds.Height);
    }

    private IBrush Resource(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : Brushes.Transparent;
}
