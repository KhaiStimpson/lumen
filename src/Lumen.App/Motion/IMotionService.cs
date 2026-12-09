using Avalonia;

namespace Lumen.App.Motion;

/// <summary>
/// Motion explains a change (Gauge DESIGN.md, Motion): where something came from or went. Every role has a
/// reduced-motion equivalent: a fast crossfade or an instant change, and instant scrolls.
/// </summary>
public interface IMotionService
{
    bool ReducedMotion { get; }

    /// <summary>Morphs <paramref name="source"/> into <paramref name="destination"/> (a shared-element style transition).</summary>
    Task TransitionAsync(Visual source, Visual destination, MotionPreset preset, CancellationToken cancellationToken);

    /// <summary>Fades and lifts a control into view.</summary>
    Task RevealAsync(Visual target, MotionPreset preset, CancellationToken cancellationToken);

    /// <summary>Briefly contracts a control, e.g. the review card being left.</summary>
    Task ContractAsync(Visual target, CancellationToken cancellationToken);

    /// <summary>Drives a scroll offset to <paramref name="target"/> with a critically damped spring.</summary>
    Task SpringAsync(double from, double target, Action<double> apply, CancellationToken cancellationToken);
}
