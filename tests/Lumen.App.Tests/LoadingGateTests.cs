using Lumen.App.Services;

namespace Lumen.App.Tests;

/// <summary>Gauge loading (DESIGN.md "Loading"): no loader for quick work, and none that blinks.</summary>
public sealed class LoadingGateTests
{
    [Fact]
    public async Task AHundredMillisecondLoadShowsNoLoader()
    {
        ManualTime time = new();
        LoadingGate gate = new(time);

        gate.IsBusy = true;
        await time.AdvanceAsync(TimeSpan.FromMilliseconds(100));
        gate.IsBusy = false;
        await time.AdvanceAsync(TimeSpan.FromSeconds(1));

        Assert.False(gate.IsShown);
    }

    [Fact]
    public async Task ALoaderThatAppearedStaysForAtLeastFourHundredMilliseconds()
    {
        ManualTime time = new();
        LoadingGate gate = new(time);

        gate.IsBusy = true;
        await time.AdvanceAsync(TimeSpan.FromMilliseconds(300));
        Assert.True(await SettlesAsync(() => gate.IsShown));

        await time.AdvanceAsync(TimeSpan.FromMilliseconds(50));
        gate.IsBusy = false;
        await time.AdvanceAsync(TimeSpan.FromMilliseconds(349));
        Assert.True(gate.IsShown);

        await time.AdvanceAsync(TimeSpan.FromMilliseconds(1));
        Assert.True(await SettlesAsync(() => !gate.IsShown));
    }

    /// <summary>The clock is the test's, but the gate's continuations run on the thread pool, which may be busy.</summary>
    private static async Task<bool> SettlesAsync(Func<bool> condition)
    {
        for (int i = 0; i < 1000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        return condition();
    }

    /// <summary>A clock the test moves: timers fire when it passes their due time.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new(this, callback, state);
            timer.Change(dueTime, period);
            lock (_timers)
            {
                _timers.Add(timer);
            }

            return timer;
        }

        public async Task AdvanceAsync(TimeSpan by)
        {
            DateTimeOffset end = _now + by;
            while (true)
            {
                ManualTimer? next;
                lock (_timers)
                {
                    next = _timers.Where(t => t.Due is { } due && due <= end).MinBy(t => t.Due);
                }

                if (next is null)
                {
                    break;
                }

                _now = next.Due!.Value;
                next.Fire();
                await Task.Yield();
                await Task.Delay(20);
            }

            _now = end;
            await Task.Delay(20);
        }

        private sealed class ManualTimer(ManualTime owner, TimerCallback callback, object? state) : ITimer
        {
            public DateTimeOffset? Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : owner._now + dueTime;
                return true;
            }

            public void Fire()
            {
                Due = null;
                callback(state);
            }

            public void Dispose() => Due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
