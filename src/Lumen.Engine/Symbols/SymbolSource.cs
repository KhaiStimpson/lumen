using Lumen.Code.Symbols;

namespace Lumen.Engine.Symbols;

/// <summary>
/// One review's code workspaces, possibly still being built: the head side starts with the review, the base side
/// (the merge-base) on the first base request. Queries wait for the build; a build that failed leaves a reason in words
/// and every answer for that side says "not available" with it. Once a side's C# workspace is built, its views,
/// scripts and stylesheets are read in the background.
/// </summary>
public sealed class SymbolSource : IDisposable
{
    private readonly Lock _gate = new();
    private readonly SymbolChange _change;
    private readonly SymbolChange _baseChange;
    private readonly Func<Task<CodeWorkspace>>? _buildBase;
    private readonly Action<Exception>? _failed;
    private Task<CodeWorkspace?> _head;
    private Task<CodeWorkspace?>? _base;

    private SymbolSource(Task<CodeWorkspace?> head, SymbolChange change, Func<Task<CodeWorkspace>>? buildBase = null, SymbolChange? baseChange = null, Action<Exception>? failed = null)
    {
        _head = head;
        _change = change;
        _buildBase = buildBase;
        _baseChange = baseChange ?? SymbolChange.None;
        _failed = failed;
    }

    /// <summary>Why there are no symbols, once the build has failed; null otherwise.</summary>
    public string? Problem { get; private set; }

    /// <summary>Why the base side has no symbols, once its build has failed (or there is none to build); null otherwise.</summary>
    public string? BaseProblem { get; private set; }

    /// <summary>The head workspace, or null once its build has failed (never faults).</summary>
    public Task<CodeWorkspace?> Completion => _head;

    /// <summary>The base workspace's build, once a base request started it; null before.</summary>
    public Task<CodeWorkspace?>? BaseCompletion
    {
        get
        {
            lock (_gate)
            {
                return _base;
            }
        }
    }

    public SymbolChange Change => _change;

    /// <summary>A workspace already built (tests, tools); <paramref name="baseWorkspace"/> answers the base side when given.</summary>
    public static SymbolSource Ready(CodeWorkspace workspace, SymbolChange change, CodeWorkspace? baseWorkspace = null, SymbolChange? baseChange = null)
    {
        _ = workspace.WebReadyAsync();
        SymbolSource source = new(Task.FromResult<CodeWorkspace?>(workspace), change, baseChange: baseChange);
        if (baseWorkspace is not null)
        {
            _ = baseWorkspace.WebReadyAsync();
            source._base = Task.FromResult<CodeWorkspace?>(baseWorkspace);
        }

        return source;
    }

    public static SymbolSource Unavailable(string reason) => new(Task.FromResult<CodeWorkspace?>(null), SymbolChange.None) { Problem = reason, BaseProblem = reason };

    /// <summary>
    /// Starts building the head; a failure becomes <see cref="Problem"/>, never an exception for the caller. The base is
    /// built by <paramref name="buildBase"/> when first asked for.
    /// </summary>
    public static SymbolSource Start(Func<Task<CodeWorkspace>> build, SymbolChange change, Action<Exception>? failed = null, Func<Task<CodeWorkspace>>? buildBase = null, SymbolChange? baseChange = null)
    {
        SymbolSource source = new(Task.FromResult<CodeWorkspace?>(null), change, buildBase, baseChange, failed);
        source._head = Task.Run(async () =>
        {
            try
            {
                CodeWorkspace workspace = await build().ConfigureAwait(false);

                // Views, scripts and stylesheets are read in the background: C# answers never wait for them.
                _ = workspace.WebReadyAsync();
                return (CodeWorkspace?)workspace;
            }
            catch (OperationCanceledException)
            {
                source.Problem = "Symbol loading was stopped.";
                return null;
            }
#pragma warning disable CA1031 // Roslyn over any repository: the failure is reported as the symbols problem.
            catch (Exception ex)
#pragma warning restore CA1031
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
        CodeWorkspace? workspace = await _head.WaitAsync(cancellationToken).ConfigureAwait(false);
        return workspace is null ? null : new SymbolQueries(workspace, _change);
    }

    /// <summary>
    /// The base side's queries: the first call starts building the merge-base workspace (never at session start), later
    /// calls wait for that build. Null when it can't be built; <see cref="BaseProblem"/> says why.
    /// </summary>
    public async Task<SymbolQueries?> BaseAsync(CancellationToken cancellationToken)
    {
        Task<CodeWorkspace?> build;
        lock (_gate)
        {
            if (_base is null)
            {
                if (_buildBase is null)
                {
                    BaseProblem ??= "Symbols for the base side aren't available for this review.";
                    _base = Task.FromResult<CodeWorkspace?>(null);
                }
                else
                {
                    Func<Task<CodeWorkspace>> buildBase = _buildBase;
                    _base = Task.Run(async () =>
                    {
                        try
                        {
                            CodeWorkspace workspace = await buildBase().ConfigureAwait(false);
                            _ = workspace.WebReadyAsync();
                            return (CodeWorkspace?)workspace;
                        }
                        catch (OperationCanceledException)
                        {
                            BaseProblem = "Loading the base side's symbols was stopped.";
                            return null;
                        }
#pragma warning disable CA1031 // Roslyn over any repository: the failure is reported as the symbols problem.
                        catch (Exception ex)
#pragma warning restore CA1031
                        {
                            BaseProblem = $"The base side's symbols couldn't be loaded ({ex.GetType().Name}: {ex.Message}).";
                            _failed?.Invoke(ex);
                            return null;
                        }
                    });
                }
            }

            build = _base;
        }

        CodeWorkspace? workspace = await build.WaitAsync(cancellationToken).ConfigureAwait(false);
        return workspace is null ? null : new SymbolQueries(workspace, _baseChange);
    }

    public void Dispose()
    {
        Release(_head);
        if (BaseCompletion is { } baseBuild)
        {
            Release(baseBuild);
        }
    }

    private static void Release(Task<CodeWorkspace?> build)
    {
        if (build.IsCompletedSuccessfully)
        {
#pragma warning disable SR5011 // Never blocks: the task has completed successfully.
            build.Result?.Dispose();
#pragma warning restore SR5011
        }
        else
        {
#pragma warning disable SR5011 // Never blocks: the continuation only runs once the task has completed successfully.
            build.ContinueWith(t => t.Result?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
#pragma warning restore SR5011
        }
    }
}
