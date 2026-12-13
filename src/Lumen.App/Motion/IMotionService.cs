using Avalonia;

namespace Lumen.App.Motion;

/// <summary>
/// Motion explains a change (Gauge DESIGN.md, Motion): where something came from or went. Every role has a
/// reduced-motion equivalent: a fast crossfade or an instant change, and instant scrolls.
/// </summary>
public interface IMotionService
{
    bool ReducedMotion { get; }

    /// <summary>Reveal: fades a control in, growing from 0.96 (menus, popovers, toasts).</summary>
    Task RevealAsync(Visual target, MotionPreset preset, CancellationToken cancellationToken);

    /// <summary>Panel: the palette or a dialog arriving, a fade with a 0.98 scale.</summary>
    Task DialogInAsync(Visual target, CancellationToken cancellationToken);

    /// <summary>Panel: the inspector sheet sliding in from the right.</summary>
    Task PanelInAsync(Visual target, CancellationToken cancellationToken);

    /// <summary>Navigate between peers: a fast crossfade.</summary>
    Task CrossfadeAsync(Visual target, CancellationToken cancellationToken);

    /// <summary>Layout: a list fading in as a whole.</summary>
    Task FadeInAsync(Visual target, CancellationToken cancellationToken);

    /// <summary>Drives a scroll offset to <paramref name="target"/> with a critically damped spring.</summary>
    Task SpringAsync(double from, double target, Action<double> apply, CancellationToken cancellationToken);
}
