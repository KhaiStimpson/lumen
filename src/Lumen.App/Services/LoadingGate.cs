using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.App.Motion;

namespace Lumen.App.Services;

/// <summary>
/// When to show a loader (Gauge DESIGN.md "Loading"): only after loading-delay, so quick work never flashes one, and
/// then for at least loading-min, so it never blinks. Set <see cref="IsBusy"/>; bind the loader to <see cref="IsShown"/>.
/// </summary>
public sealed partial class LoadingGate(TimeProvider time) : ObservableObject
{
    // Each change of IsBusy starts a new generation; a wait that wakes up in an older one does nothing.
    private int _generation;
    private DateTimeOffset _shownAt;

    /// <summary>Whether the loader is on screen.</summary>
    [ObservableProperty]
    public partial bool IsShown { get; private set; }

    /// <summary>Whether the work is running; the loader follows with the delay and the minimum.</summary>
    public bool IsBusy
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            int generation = ++_generation;
            _ = value ? ShowLaterAsync(generation) : HideAsync(generation);
        }
    }

    private async Task ShowLaterAsync(int generation)
    {
        if (IsShown)
        {
            return;
        }

        await Task.Delay(GaugeMotion.LoadingDelay, time).ConfigureAwait(true);
        if (generation == _generation)
        {
            _shownAt = time.GetUtcNow();
            IsShown = true;
        }
    }

    private async Task HideAsync(int generation)
    {
        if (!IsShown)
        {
            return;
        }

        TimeSpan left = GaugeMotion.LoadingMin - (time.GetUtcNow() - _shownAt);
        if (left > TimeSpan.Zero)
        {
            await Task.Delay(left, time).ConfigureAwait(true);
        }

        if (generation == _generation)
        {
            IsShown = false;
        }
    }
}
