namespace Lumen.Engine.Hosting;

/// <summary>
/// Counts what the engine is in the middle of: reviews loading, symbols being built, requests being answered. Whatever
/// must stay out of their way asks <see cref="IsUnderWay"/>; how much the engine allocates doesn't tell, as a load can
/// spend a minute waiting for git.
/// </summary>
public sealed class EngineWork
{
    private int _running;

    public bool IsUnderWay => Volatile.Read(ref _running) > 0;

    /// <summary>Work is under way until the result is disposed.</summary>
    public IDisposable Begin()
    {
        Interlocked.Increment(ref _running);
        return new Item(this);
    }

    private sealed class Item(EngineWork work) : IDisposable
    {
        private EngineWork? _work = work;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _work, null) is { } owner)
            {
                Interlocked.Decrement(ref owner._running);
            }
        }
    }
}
