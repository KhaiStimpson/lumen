using Lumen.Roslyn.Symbols;

namespace Lumen.Engine.Symbols;

/// <summary>
/// One review's code workspaces (head side today), possibly still being built. Queries wait for the build; a build
/// that failed leaves a reason in words and every answer says "not available" with it.
/// </summary>
public sealed class SymbolSource : IDisposable
{
    private Task<CodeWorkspace?> _head;
    private readonly SymbolChange _change;

    private SymbolSource(Task<CodeWorkspace?> head, SymbolChange change)
    {
        _head = head;
        _change = change;
    }

    /// <summary>Why there are no symbols, once the build has failed; null otherwise.</summary>
    public string? Problem { get; private set; }

    /// <summary>The head workspace, or null once its build has failed (never faults).</summary>
    public Task<CodeWorkspace?> Completion => _head;

    public SymbolChange Change => _change;

    /// <summary>A workspace already built (tests, tools).</summary>
    public static SymbolSource Ready(CodeWorkspace workspace, SymbolChange change) => new(Task.FromResult<CodeWorkspace?>(workspace), change);

    public static SymbolSource Unavailable(string reason) => new(Task.FromResult<CodeWorkspace?>(null), SymbolChange.None) { Problem = reason };

    /// <summary>Starts building; a failure becomes <see cref="Problem"/>, never an exception for the caller.</summary>
    public static SymbolSource Start(Func<Task<CodeWorkspace>> build, SymbolChange change, Action<Exception>? failed = null)
    {
        var source = new SymbolSource(Task.FromResult<CodeWorkspace?>(null), change);
        source._head = Task.Run(async () =>
        {
            try
            {
                return (CodeWorkspace?)await build().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                source.Problem = "Symbol loading was stopped.";
                return null;
            }
            catch (Exception ex)
            {
                source.Problem = $"Symbols couldn't be loaded ({ex.GetType().Name}: {ex.Message}).";
                failed?.Invoke(ex);
                return null;
            }
        });
        return source;
    }

    /// <summary>The head side's queries once its workspace is built; null when it couldn't be.</summary>
    public async Task<SymbolQueries?> HeadAsync(CancellationToken cancellationToken)
    {
        var workspace = await _head.WaitAsync(cancellationToken).ConfigureAwait(false);
        return workspace is null ? null : new SymbolQueries(workspace, _change);
    }

    public void Dispose()
    {
        if (_head.IsCompletedSuccessfully)
        {
            _head.Result?.Dispose();
        }
        else
        {
            _head.ContinueWith(t => t.Result?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }
    }
}
