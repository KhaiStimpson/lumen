using System.Collections.Concurrent;
using System.ComponentModel;
using Lumen.ParseWorker;

namespace Lumen.Code.TypeScript;

/// <summary>
/// Workers kept for the next file, started when first needed and ended once no file has come for a while: each keeps the
/// memory of the largest file it read. A worker that was killed or died is replaced; what it was
/// parsing isn't tried again. When none can be started the file isn't read either: a review without its TypeScript facts
/// is better than no review.
/// </summary>
internal sealed class ParseWorkerPool : IDisposable
{
    /// <summary>Long enough to read a repository or follow a few names without starting workers again.</summary>
    public static readonly TimeSpan MaxIdle = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _free;
    private readonly Func<CancellationToken, ParseWorkerProcess> _start;
    private readonly ConcurrentBag<ParseWorkerProcess> _idle = [];
    private readonly ITimer _unused;

    public ParseWorkerPool(int size, Func<CancellationToken, ParseWorkerProcess> start, TimeProvider time)
    {
        _free = new SemaphoreSlim(size);
        _start = start;
        _unused = time.CreateTimer(_ => EndIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public TypeScriptTree? Parse(ScriptGrammar grammar, string text, TimeSpan limit, CancellationToken cancellationToken)
    {
        _free.Wait(cancellationToken);
        try
        {
            ParseWorkerProcess? worker = Take(cancellationToken);
            if (worker is null)
            {
                return null;
            }

            try
            {
                // From here, not from the call: waiting for a turn isn't the file's doing.
                using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                stop.CancelAfter(limit);
                TypeScriptTree? tree = worker.Parse(grammar, text, stop.Token);
                cancellationToken.ThrowIfCancellationRequested();
                return tree;
            }
            finally
            {
                if (worker.IsUsable)
                {
                    _idle.Add(worker);
                    _unused.Change(MaxIdle, Timeout.InfiniteTimeSpan);
                }
                else
                {
                    worker.Dispose();
                }
            }
        }
        finally
        {
            _free.Release();
        }
    }

    /// <summary>A kept worker or a new one, or null when none can be started. Those that died since their last file are cleared away.</summary>
    private ParseWorkerProcess? Take(CancellationToken cancellationToken)
    {
        while (_idle.TryTake(out ParseWorkerProcess? worker))
        {
            if (!worker.HasExited)
            {
                return worker;
            }

            worker.Dispose();
        }

        try
        {
            return _start(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>A worker taken for a file is not idle: it is left alone, and comes back.</summary>
    private void EndIdle()
    {
        while (_idle.TryTake(out ParseWorkerProcess? worker))
        {
            worker.Dispose();
        }
    }

    public void Dispose()
    {
        _unused.Dispose();
        EndIdle();
        _free.Dispose();
    }
}
