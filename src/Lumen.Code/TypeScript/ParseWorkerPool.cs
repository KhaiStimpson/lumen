using System.Collections.Concurrent;
using System.ComponentModel;
using Lumen.ParseWorker;

namespace Lumen.Code.TypeScript;

/// <summary>
/// Workers kept for the next file, started when first needed. A worker that was killed or died is replaced; what it was
/// parsing isn't tried again. When none can be started the file isn't read either: a review without its TypeScript facts
/// is better than no review.
/// </summary>
internal sealed class ParseWorkerPool(int size, Func<CancellationToken, ParseWorkerProcess> start) : IDisposable
{
    private readonly SemaphoreSlim _free = new(size);
    private readonly ConcurrentBag<ParseWorkerProcess> _idle = [];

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
            return start(cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or Win32Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    public void Dispose()
    {
        while (_idle.TryTake(out ParseWorkerProcess? worker))
        {
            worker.Dispose();
        }

        _free.Dispose();
    }
}
