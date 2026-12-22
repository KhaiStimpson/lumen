using System.Collections.Concurrent;
using Lumen.ParseWorker;

namespace Lumen.Code.TypeScript;

/// <summary>
/// Workers kept for the next file, started when first needed. A worker that was killed or died is replaced; what it was
/// parsing isn't tried again.
/// </summary>
internal sealed class ParseWorkerPool(int size) : IDisposable
{
    private readonly SemaphoreSlim _free = new(size);
    private readonly ConcurrentBag<ParseWorkerProcess> _idle = [];

    public TypeScriptTree? Parse(ScriptGrammar grammar, string text, TimeSpan limit, CancellationToken cancellationToken)
    {
        _free.Wait(cancellationToken);
        try
        {
            ParseWorkerProcess worker = _idle.TryTake(out ParseWorkerProcess? idle) ? idle : new ParseWorkerProcess();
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

    public void Dispose()
    {
        while (_idle.TryTake(out ParseWorkerProcess? worker))
        {
            worker.Dispose();
        }

        _free.Dispose();
    }
}
