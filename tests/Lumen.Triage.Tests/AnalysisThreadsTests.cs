using System.Collections.Concurrent;
using Lumen.Code;

namespace Lumen.Triage.Tests;

public sealed class AnalysisThreadsTests
{
    [Fact]
    public async Task LoadsSideBySideShareTheThreadsAndLeaveSomeForRequests()
    {
        int running = 0;
        ConcurrentBag<int> seen = [];
        void Work(int _)
        {
            seen.Add(Interlocked.Increment(ref running));
            Thread.SpinWait(200_000);
            Interlocked.Decrement(ref running);
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Parallel.For(0, 50, AnalysisThreads.Options(), Work), TestContext.Current.CancellationToken)));

        Assert.Equal(200, seen.Count);
        Assert.InRange(seen.Max(), 1, Math.Max(1, Environment.ProcessorCount - 3));
    }

    [Fact]
    public async Task ALoopInsideALoopFinishes()
    {
        int done = 0;

        await Task.Run(
            () => Parallel.For(0, 100, AnalysisThreads.Options(), _ => Parallel.For(0, 20, AnalysisThreads.Options(), _ => Interlocked.Increment(ref done))),
            TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2_000, done);
    }
}
