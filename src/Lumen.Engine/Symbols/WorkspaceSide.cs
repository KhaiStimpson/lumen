using System.Diagnostics;
using Lumen.Code.Symbols;

namespace Lumen.Engine.Symbols;

/// <summary>
/// One side's workspace: built when first asked for, lent to the queries that read it, and let go between them. The next
/// query after that builds it again. A workspace let go while queries still read it is disposed when the last one is done.
/// </summary>
internal sealed class WorkspaceSide(
    SymbolChange change,
    Func<WorkspaceBuild, Task<CodeWorkspace>>? build,
    Func<Exception, string> describe,
    TimeProvider time,
    Action<CodeWorkspace?, string?, TimeSpan>? built = null)
{
    private readonly Lock _gate = new();
    private Load? _current;
    private bool _closed;

    /// <summary>Why the side has no workspace, once building it has failed (or there is none to build); null otherwise.</summary>
    public string? Problem { get; private set; }

    /// <summary>The build under way or done; null before the first one and once its workspace was let go. Never faults.</summary>
    public Task<CodeWorkspace?>? Completion
    {
        get
        {
            lock (_gate)
            {
                return _current?.Completion;
            }
        }
    }

    /// <summary>Its workspace was let go, so the next query builds it again.</summary>
    public bool WasReleased { get; private set; }

    /// <summary>A side over a workspace that exists already; it is kept until the side is closed.</summary>
    public static WorkspaceSide Over(CodeWorkspace? workspace, SymbolChange change, string? problem = null)
    {
        _ = workspace?.WebReadyAsync();
        return new WorkspaceSide(change, null, ex => ex.Message, TimeProvider.System)
        {
            Problem = problem,
            _current = new Load { Completion = Task.FromResult(workspace) },
        };
    }

    /// <summary>Starts the build unless it is under way or done.</summary>
    public void Start()
    {
        lock (_gate)
        {
            _ = CurrentLoad();
        }
    }

    /// <summary>The side's queries once its workspace is built, for as long as the lease is held; null when it can't be built.</summary>
    public async Task<SymbolLease?> BorrowAsync(CancellationToken cancellationToken)
    {
        Load load;
        lock (_gate)
        {
            load = CurrentLoad();
            load.Users++;
        }

        CodeWorkspace? workspace = null;
        try
        {
            workspace = await load.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (workspace is null)
            {
                Return(load);
            }
        }

        return workspace is null ? null : new SymbolLease(workspace, change, () => Return(load));
    }

    /// <summary>Lets the workspace go, whether built or under way; false when there was none.</summary>
    public bool Release()
    {
        lock (_gate)
        {
            return build is not null && ReleaseCurrent();
        }
    }

    /// <summary>Lets a finished workspace go when no query has read it since <paramref name="since"/>.</summary>
    public bool ReleaseUnused(DateTimeOffset since)
    {
        lock (_gate)
        {
            return build is not null && _current is { Users: 0, Completion.IsCompleted: true } load && load.LastUsed <= since && ReleaseCurrent();
        }
    }

    /// <summary>The finished workspace when no query has read it since <paramref name="since"/>; null otherwise.</summary>
    public CodeWorkspace? Unused(DateTimeOffset since)
    {
        lock (_gate)
        {
#pragma warning disable SR5011 // Never blocks: the task has completed.
            return _current is { Users: 0, Completion.IsCompletedSuccessfully: true } load && load.LastUsed <= since ? load.Completion.Result : null;
#pragma warning restore SR5011
        }
    }

    /// <summary>Lets the workspace go for good: later queries get none.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _ = _current?.Stop.CancelAsync();
            ReleaseCurrent();
        }
    }

    private Load CurrentLoad()
    {
        if (_current is { } current)
        {
            return current;
        }

        if (_closed || build is null)
        {
            return new Load { Completion = Task.FromResult<CodeWorkspace?>(null) };
        }

        Problem = null;
        Load load = _current = new Load { LastUsed = time.GetUtcNow() };
        load.Completion = Task.Run(() => BuildAsync(build, load));
        _ = AnnounceAsync(load);
        return load;
    }

    private async Task<CodeWorkspace?> BuildAsync(Func<WorkspaceBuild, Task<CodeWorkspace>> start, Load load)
    {
        try
        {
            CodeWorkspace workspace = await start(new WorkspaceBuild(action => UnlessReplaced(load, action), load.Stop.Token)).ConfigureAwait(false);
            if (!load.Stop.IsCancellationRequested)
            {
                // Views, scripts and stylesheets are read in the background: C# answers never wait for them.
                _ = workspace.WebReadyAsync();
            }

            return workspace;
        }
#pragma warning disable CA1031 // Roslyn over any repository: the failure is reported as the symbols problem.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            lock (_gate)
            {
                // A build let go has nobody waiting, and must not explain the one that may have replaced it.
                if (_closed || _current == load)
                {
                    Problem = describe(ex);
                }
            }

            return null;
        }
    }

    /// <summary>Tells the owner once the build is done, after <see cref="Completion"/> is; not when it was let go half-way.</summary>
    private async Task AnnounceAsync(Load load)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        CodeWorkspace? workspace = await load.Completion.ConfigureAwait(false);
        UnlessReplaced(load, () =>
        {
            if (workspace is not null || !load.Released)
            {
                built?.Invoke(workspace, Problem, stopwatch.Elapsed);
            }
        });
    }

    /// <summary>Under the lock, so the load can't be replaced between the check and the action.</summary>
    private void UnlessReplaced(Load load, Action action)
    {
        lock (_gate)
        {
            if (_current is null || _current == load)
            {
                action();
            }
        }
    }

    private bool ReleaseCurrent()
    {
        if (_current is not { } load)
        {
            return false;
        }

        _current = null;
        load.Released = true;
        WasReleased = true;
        if (load.Users == 0)
        {
            Discard(load);
        }

        return true;
    }

    private void Return(Load load)
    {
        lock (_gate)
        {
            load.Users--;
            load.LastUsed = time.GetUtcNow();
            if (load.Released && load.Users == 0)
            {
                Discard(load);
            }
        }
    }

    private static void Discard(Load load)
    {
        // Not Cancel: it would run whatever waits on the token here, under the lock.
        _ = load.Stop.CancelAsync();
        if (load.Completion.IsCompletedSuccessfully)
        {
#pragma warning disable SR5011 // Never blocks: the task has completed successfully.
            load.Completion.Result?.Dispose();
#pragma warning restore SR5011
            return;
        }

#pragma warning disable SR5011 // Never blocks: the continuation only runs once the task has completed successfully.
        load.Completion.ContinueWith(t => t.Result?.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
#pragma warning restore SR5011
    }

    private sealed class Load
    {
        public Task<CodeWorkspace?> Completion { get; set; } = null!;

        public CancellationTokenSource Stop { get; } = new();

        public int Users { get; set; }

        public DateTimeOffset LastUsed { get; set; }

        public bool Released { get; set; }
    }
}
