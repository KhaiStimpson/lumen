using Lumen.Code.Symbols;

namespace Lumen.Engine.Symbols;

/// <summary>
/// One review's code workspaces, possibly still being built: the head side starts with the review, the base side
/// (the merge-base) on the first base request. Queries wait for the build; a build that failed leaves a reason in words
/// and every answer for that side says "not available" with it. Once a side's C# workspace is built, its views,
/// scripts and stylesheets are read in the background. Either side can be let go: the next query builds it again.
/// </summary>
public sealed class SymbolSource : IDisposable
{
    private const string NoBase = "Symbols for the base side aren't available for this review.";

    private readonly WorkspaceSide _head;
    private readonly WorkspaceSide _base;

    private SymbolSource(WorkspaceSide head, WorkspaceSide @base)
    {
        _head = head;
        _base = @base;
    }

    /// <summary>Why there are no symbols, once the build has failed; null otherwise.</summary>
    public string? Problem => _head.Problem;

    /// <summary>Why the base side has no symbols, once its build has failed (or there is none to build); null otherwise.</summary>
    public string? BaseProblem => _base.Problem;

    /// <summary>The head workspace, or null once its build has failed or while it is let go (never faults).</summary>
    public Task<CodeWorkspace?> Completion => _head.Completion ?? Task.FromResult<CodeWorkspace?>(null);

    /// <summary>The base workspace's build, once a base request started it; null before, and while it is let go.</summary>
    public Task<CodeWorkspace?>? BaseCompletion => _base.Completion;

    /// <summary>A workspace already built (tests, tools); <paramref name="baseWorkspace"/> answers the base side when given.</summary>
    public static SymbolSource Ready(CodeWorkspace workspace, SymbolChange change, CodeWorkspace? baseWorkspace = null, SymbolChange? baseChange = null) =>
        new(WorkspaceSide.Over(workspace, change), WorkspaceSide.Over(baseWorkspace, baseChange ?? SymbolChange.None, baseWorkspace is null ? NoBase : null));

    public static SymbolSource Unavailable(string reason) =>
        new(WorkspaceSide.Over(null, SymbolChange.None, reason), WorkspaceSide.Over(null, SymbolChange.None, reason));

    /// <summary>
    /// Starts building the head; a failure becomes <see cref="Problem"/>, never an exception for the caller. The base is
    /// built by <paramref name="buildBase"/> when first asked for. Both are called again when their side was let go.
    /// </summary>
    /// <param name="headBuilt">Hears of each finished head build: its workspace or the problem, and how long it took.</param>
    public static SymbolSource Start(
        Func<CancellationToken, Task<CodeWorkspace>> build,
        SymbolChange change,
        Func<CancellationToken, Task<CodeWorkspace>> buildBase,
        SymbolChange baseChange,
        TimeProvider time,
        Action<Exception>? failed = null,
        Action<CodeWorkspace?, string?, TimeSpan>? headBuilt = null)
    {
        WorkspaceSide head = new(change, build, ex => Describe(ex, "Symbol loading was stopped.", "Symbols couldn't be loaded", failed), time, headBuilt);
        WorkspaceSide @base = new(baseChange, buildBase, ex => Describe(ex, "Loading the base side's symbols was stopped.", "The base side's symbols couldn't be loaded", failed), time);
        head.Start();
        return new SymbolSource(head, @base);
    }

    /// <summary>The head side's queries once its workspace is built; null when it couldn't be. Dispose the lease when done.</summary>
    public Task<SymbolLease?> HeadAsync(CancellationToken cancellationToken) => _head.BorrowAsync(cancellationToken);

    /// <summary>
    /// The base side's queries: the first call starts building the merge-base workspace (never at session start), later
    /// calls wait for that build. Null when it can't be built; <see cref="BaseProblem"/> says why.
    /// </summary>
    public Task<SymbolLease?> BaseAsync(CancellationToken cancellationToken) => _base.BorrowAsync(cancellationToken);

    /// <summary>
    /// Keeps the head's workspace for work that reads <see cref="Completion"/>, loading it again if it was let go. Null when
    /// it is still loading for the first time, which isn't waited for.
    /// </summary>
    public async Task<SymbolLease?> KeepHeadAsync(CancellationToken cancellationToken) =>
        _head.WasReleased || Completion.IsCompleted ? await _head.BorrowAsync(cancellationToken).ConfigureAwait(false) : null;

    /// <summary>Starts loading the head again if it was let go: someone is looking at the review.</summary>
    public void Resume() => _head.Start();

    /// <summary>Lets both workspaces go until they are asked for; false when there was neither.</summary>
    public bool Release()
    {
        bool head = _head.Release();
        return _base.Release() || head;
    }

    /// <summary>Lets the base workspace go when no query has read it since <paramref name="since"/>.</summary>
    public bool ReleaseBaseUnused(DateTimeOffset since) => _base.ReleaseUnused(since);

    /// <summary>The workspaces no query has read since <paramref name="since"/>.</summary>
    public IEnumerable<CodeWorkspace> Unused(DateTimeOffset since) => new[] { _head.Unused(since), _base.Unused(since) }.OfType<CodeWorkspace>();

    /// <summary>Lets both workspaces go for good.</summary>
    public void Dispose()
    {
        _head.Close();
        _base.Close();
    }

    private static string Describe(Exception ex, string stopped, string couldNot, Action<Exception>? failed)
    {
        if (ex is OperationCanceledException)
        {
            return stopped;
        }

        failed?.Invoke(ex);
        return $"{couldNot} ({ex.GetType().Name}: {ex.Message}).";
    }
}
