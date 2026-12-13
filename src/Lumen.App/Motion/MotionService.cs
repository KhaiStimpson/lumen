using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Styling;

namespace Lumen.App.Motion;

public sealed class MotionService(Func<bool> reducedMotion, TimeProvider time) : IMotionService
{
    private static readonly Easing Decelerate = GaugeMotion.EaseEnter;

    public bool ReducedMotion => reducedMotion();

    public static readonly TimeSpan Fast = GaugeMotion.Fast;

    public static readonly TimeSpan Base = GaugeMotion.Base;

    public static readonly TimeSpan Slow = GaugeMotion.Slow;

    public static TimeSpan DurationFor(MotionPreset preset) => preset switch
    {
        MotionPreset.State or MotionPreset.Reveal => Fast,
        MotionPreset.Direct => Slow,
        _ => Base,
    };

    /// <summary>Reveal (menus, popovers, toasts): a fast fade, growing from 0.96 at the anchor.</summary>
    public async Task RevealAsync(Visual target, MotionPreset preset, CancellationToken cancellationToken)
    {
        if (ReducedMotion)
        {
            await SafeAsync(target, () => FadeAsync(target, 0, 1, Fast, cancellationToken)).ConfigureAwait(true);
            return;
        }

        TimeSpan duration = DurationFor(preset);
        target.RenderTransformOrigin = RelativePoint.Center;
        await SafeAsync(target, () => Task.WhenAll(
            TransformAsync(target, "scale(0.96)", "scale(1)", duration, Decelerate, cancellationToken),
            FadeAsync(target, 0, 1, duration, cancellationToken))).ConfigureAwait(true);
    }

    /// <summary>Panel in (the palette and dialogs): a fade with a 0.98 scale over motion-base, ease-enter.</summary>
    public async Task DialogInAsync(Visual target, CancellationToken cancellationToken)
    {
        if (ReducedMotion)
        {
            await SafeAsync(target, () => FadeAsync(target, 0, 1, Fast, cancellationToken)).ConfigureAwait(true);
            return;
        }

        target.RenderTransformOrigin = RelativePoint.Center;
        await SafeAsync(target, () => Task.WhenAll(
            TransformAsync(target, "scale(0.98)", "scale(1)", Base, Decelerate, cancellationToken),
            FadeAsync(target, 0, 1, Base, cancellationToken))).ConfigureAwait(true);
    }

    /// <summary>Panel in (the inspector sheet): slides motion-shift in from the right over motion-base, ease-enter.</summary>
    public async Task PanelInAsync(Visual target, CancellationToken cancellationToken)
    {
        if (ReducedMotion)
        {
            await SafeAsync(target, () => FadeAsync(target, 0, 1, Fast, cancellationToken)).ConfigureAwait(true);
            return;
        }

        await SafeAsync(target, () => Task.WhenAll(
            TransformAsync(target, Invariant($"translate({GaugeMotion.Shift:0}px, 0px)"), "translate(0px, 0px)", Base, Decelerate, cancellationToken),
            FadeAsync(target, 0, 1, Base, cancellationToken))).ConfigureAwait(true);
    }

    /// <summary>Navigate between peers (the rail's sections): a fast crossfade, no movement.</summary>
    public Task CrossfadeAsync(Visual target, CancellationToken cancellationToken) =>
        SafeAsync(target, () => FadeAsync(target, ReducedMotion ? 1 : 0, 1, Fast, cancellationToken));

    /// <summary>Layout (a list that has loaded): the whole list fades in over motion-base, never row by row.</summary>
    public Task FadeInAsync(Visual target, CancellationToken cancellationToken) =>
        ReducedMotion ? Task.CompletedTask : SafeAsync(target, () => FadeAsync(target, 0, 1, Base, cancellationToken));

    public async Task SpringAsync(double from, double target, Action<double> apply, CancellationToken cancellationToken)
    {
        if (ReducedMotion || Math.Abs(target - from) < 1)
        {
            apply(target);
            return;
        }

        // Critically damped spring: fast, no overshoot, settles in roughly 250–320 ms.
        const double stiffness = 260;
        double damping = 2 * Math.Sqrt(stiffness);
        double position = from;
        double velocity = 0.0;
        DateTime last = time.GetUtcNow().UtcDateTime;
        DateTime started = last;

        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(Services.Timings.SpringStep, CancellationToken.None).ConfigureAwait(true);
            DateTime now = time.GetUtcNow().UtcDateTime;
            double dt = Math.Min((now - last).TotalSeconds, 1 / 30.0);
            last = now;

            // Semi-implicit Euler in a few sub-steps for stability.
            for (int i = 0; i < 4; i++)
            {
                double h = dt / 4;
                double acceleration = (-stiffness * (position - target)) - (damping * velocity);
                velocity += acceleration * h;
                position += velocity * h;
            }

            apply(position);
            if ((Math.Abs(position - target) < 0.5 && Math.Abs(velocity) < 5) || (now - started).TotalMilliseconds > 900)
            {
                break;
            }
        }

        apply(target);
    }

    /// <summary>Motion must never break the product: whatever happens, leave the visual at rest.</summary>
    private static async Task SafeAsync(Visual target, Func<Task> animate)
    {
        try
        {
            await animate().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning($"Animation failed: {ex.Message}");
        }
        finally
        {
            target.RenderTransform = null;
            target.Opacity = 1;
        }
    }

    private static Task FadeAsync(Visual target, double from, double to, TimeSpan duration, CancellationToken cancellationToken) =>
        Animate(target, Visual.OpacityProperty, from, to, duration, Decelerate, cancellationToken);

    private static Task TransformAsync(Visual target, string from, string to, TimeSpan duration, Easing easing, CancellationToken cancellationToken) =>
        Animate(target, Visual.RenderTransformProperty, TransformOperations.Parse(from), TransformOperations.Parse(to), duration, easing, cancellationToken);

    private static string Invariant(FormattableString value) => FormattableString.Invariant(value);

    private static Task Animate(
        Animatable target,
        AvaloniaProperty property,
        object from,
        object to,
        TimeSpan duration,
        Easing easing,
        CancellationToken cancellationToken)
    {
        Animation animation = new()
        {
            Duration = duration,
            Easing = easing,
            FillMode = FillMode.None,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(property, from) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(property, to) } },
            },
        };
        return animation.RunAsync(target, cancellationToken);
    }
}
