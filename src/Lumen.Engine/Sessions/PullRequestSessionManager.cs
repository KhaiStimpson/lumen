using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Lumen.Analysis;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Mapping;
using Lumen.GitHub;

namespace Lumen.Engine.Sessions;

/// <summary>Starts, caches and replaces pull request sessions; runs the load → checkout → analyse pipeline.</summary>
public sealed partial class PullRequestSessionManager(
    IGitHubClient gitHub,
    IRepositoryWorkspace workspace,
    IReviewStore store,
    ReviewSettingsStore reviewSettings,
    TriageRunner triage,
    IPullRequestVisitStore visits,
    ILocalRepositories localRepositories,
    Review.ReviewAnalysis analysis,
    Symbols.SymbolLoader symbols,
    PullRequestPrefetcher prefetcher,
    EngineOptions options,
    TimeProvider time,
    ILogger<PullRequestSessionManager> logger) : IDisposable
{
    private readonly ConcurrentDictionary<PullRequestKey, PullRequestSession> _sessions = new();
    private readonly Lock _startGate = new();

    public PullRequestSession? Find(PullRequestKey key) => _sessions.GetValueOrDefault(key);

    public PullRequestSession GetOrStart(PullRequestKey key, bool refresh) => GetOrStart(new PullRequestTarget(key), refresh);

    /// <summary>A pull request or a local branch; a local session is found later by its synthetic key.</summary>
    public PullRequestSession GetOrStart(ReviewTarget target, bool refresh)
    {
        lock (_startGate)
        {
            using PullRequestSession probe = new(target);
            PullRequestKey key = probe.Key;
            if (_sessions.TryGetValue(key, out PullRequestSession? existing) && !(refresh && existing.IsFinished) && !existing.HasFailed)
            {
                return existing;
            }

            existing?.Cancel();
            existing?.Symbols?.Dispose();
            PullRequestSession session = new(target);
            _sessions[key] = session;
            session.Completion = Task.Run(() => RunAsync(session));
            return session;
        }
    }

    private async Task RunAsync(PullRequestSession session)
    {
        PullRequestKey key = session.Key;
        CancellationToken ct = session.Cancellation;
        Stopwatch stopwatch = Stopwatch.StartNew();

        try
        {
            (Domain.PullRequestSnapshot snapshot, IPullRequestCheckout checkout, string _, IReadOnlySet<string> viewed) = session.Target is LocalBranchTarget local
                ? await LoadLocalAsync(session, local, ct).ConfigureAwait(false)
                : await LoadPullRequestAsync(session, ct).ConfigureAwait(false);

            // Resolved once, so this run never sees a settings change half-applied; Re-analyse picks up the next one.
            ReviewSettings settings = reviewSettings.Resolve(key.Repository);
            LogSnapshotReady(logger, key, snapshot.Files.Count, stopwatch.ElapsedMilliseconds);
            await RecordOpenedAsync(session, snapshot.HeadSha, ct).ConfigureAwait(false);
            SessionReady?.Invoke(session);

            // Symbols load beside triage and slicing, after the diff is out; they never hold up the review. Whatever
            // reads the whole head (symbols, slicing) fetches the files the clone lacks first; triage reads only the
            // changed files, which git already has, so it starts now.
            symbols.Start(session, snapshot, checkout);

            // Triage needs only the snapshot and never blocks the review: null means unavailable.
            Progress(session, "triage", "Separating mechanical changes from real ones…");
            async Task<TriageResult?> TriageAsync()
            {
                TriageResult? triageResult = await triage.RunAsync(snapshot, checkout, settings, ct).ConfigureAwait(false);
                session.SetTriage(triageResult);
                if (triageResult is not null)
                {
                    session.Publish(new PullRequestEvent { TriageReady = ProtoMapper.ToProto(triageResult, snapshot, viewed) });
                }

                return triageResult;
            }

            // Slices, red flags and reviewed marks. Each degrades on its own: the review never waits on them. Slicing
            // reads and links the repository while triage runs; only grouping the changes waits for triage.
            await analysis.RunAsync(session, snapshot, checkout, settings, TriageAsync(), ct).ConfigureAwait(false);

            session.Publish(new PullRequestEvent { Complete = new AnalysisComplete { DurationMs = stopwatch.ElapsedMilliseconds } });
            LogAnalysisComplete(logger, key, stopwatch.ElapsedMilliseconds);
            session.MarkFinished(failed: false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            session.MarkFinished(failed: true);
        }
#pragma warning disable CA1031 // Any failure of the analysis is logged and published to the app as a failed review.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAnalysisFailed(logger, ex, key);
            bool isAuth = ex is GitHubAuthenticationException or GitHubApiException { StatusCode: System.Net.HttpStatusCode.Unauthorized };
            session.Publish(new PullRequestEvent
            {
                Failed = new AnalysisFailed
                {
                    Message = session.Snapshot is null ? ex.Message : $"Analysis stopped: {ex.Message}. The diff is still available.",
                    IsAuthentication = isAuth,
                },
            });

            // Degrade gracefully: a loaded diff stays usable even if analysis failed.
            session.MarkFinished(failed: session.Snapshot is null);
        }
    }

    /// <summary>GitHub, then the head and base in the blobless clone; publishes the snapshot and starts following.</summary>
    private async Task<(Domain.PullRequestSnapshot Snapshot, IPullRequestCheckout Checkout, string Viewer, IReadOnlySet<string> Viewed)> LoadPullRequestAsync(
        PullRequestSession session,
        CancellationToken ct)
    {
        PullRequestKey key = session.Key;
        Progress(session, "github", "Fetching pull request…");

        // The fetch starts as soon as the head and base are known, beside the threads, Viewed ticks and viewer calls; a
        // head and base the inbox's prefetch just saw start it before GitHub answers. Should GitHub name another head or
        // base, the checkout starts again for those.
        Task<IPullRequestCheckout>? checkoutTask = null;
        PullRequestInfo? checkoutFor = null;
        void StartCheckout(PullRequestInfo known)
        {
            if (checkoutFor is not null && checkoutFor.BaseSha == known.BaseSha && checkoutFor.HeadSha == known.HeadSha)
            {
                return;
            }

            checkoutTask?.ContinueWith(t => t.Exception, TaskScheduler.Default);
            checkoutFor = known;
            checkoutTask = workspace.CheckoutAsync(
                key,
                known.BaseSha,
                known.HeadSha,
                new InlineProgress(message => Progress(session, "repository", message)),
                ct);
        }

        if (prefetcher.Recent(key) is { } prefetched)
        {
            StartCheckout(prefetched);
        }

        PullRequestInfo info;
        string viewer;
        ReviewThreadsResult reviewState;
        IReadOnlySet<string> viewed;
        try
        {
            (info, viewer, reviewState, viewed) = await LoadFromGitHubAsync(key, StartCheckout, ct).ConfigureAwait(false);
        }
        catch
        {
            checkoutTask?.ContinueWith(t => t.Exception, TaskScheduler.Default);
            throw;
        }

        StartCheckout(info);
        IPullRequestCheckout checkout = await checkoutTask!.ConfigureAwait(false);

        Progress(session, "diff", "Reading changes…");
        ReviewSettings settings = reviewSettings.Resolve(key.Repository);
        IReadOnlyList<ChangedFile> files = ChangedFiles.FromUnifiedDiff(await checkout.GetDiffAsync(ct).ConfigureAwait(false), settings.MechanicalPaths);
        Domain.PullRequestSnapshot snapshot = new(key, info.BaseSha, info.HeadSha, checkout.MergeBaseSha, info.Metadata, files, reviewState.Threads);
        session.SetSnapshot(snapshot, checkout);
        session.ViewerLogin = viewer;
        session.Publish(new PullRequestEvent { Snapshot = ProtoMapper.ToProto(snapshot, viewer, viewed) });
        session.SetReviewState(reviewState, force: true);

        // The conversation, commits and checks come separately: the diff never waits for them.
        _ = Task.Run(() => FollowAsync(session), CancellationToken.None);
        return (snapshot, checkout, viewer, viewed);
    }

    /// <summary>A local clone, read-only: no GitHub, no threads, no posting.</summary>
    private async Task<(Domain.PullRequestSnapshot Snapshot, IPullRequestCheckout Checkout, string Viewer, IReadOnlySet<string> Viewed)> LoadLocalAsync(
        PullRequestSession session,
        LocalBranchTarget target,
        CancellationToken ct)
    {
        Progress(session, "repository", target.HeadKind == LocalHeadKind.WorkingTree ? "Snapshotting the working tree…" : "Reading the branch…");
        LocalReview local = await localRepositories.OpenAsync(target, ct).ConfigureAwait(false);
        IPullRequestCheckout checkout = local.Checkout;

        Progress(session, "diff", "Reading changes…");
        ReviewSettings settings = reviewSettings.Resolve(session.Key.Repository);
        IReadOnlyList<ChangedFile> files = ChangedFiles.FromUnifiedDiff(await checkout.GetDiffAsync(ct).ConfigureAwait(false), settings.MechanicalPaths);
        PullRequestMetadata metadata = new(
            $"{local.HeadLabel} vs {target.BaseRef}",
            local.Author,
            "local",
            false,
            target.BaseRef,
            local.HeadLabel,
            "",
            local.HasUncommittedChanges ? "Includes uncommitted changes in the working tree." : null,
            time.GetUtcNow());
        Domain.PullRequestSnapshot snapshot = new(session.Key, checkout.BaseSha, checkout.HeadSha, checkout.MergeBaseSha, metadata, files, [])
        {
            Target = target,
        };
        session.SetSnapshot(snapshot, checkout);
        session.Publish(new PullRequestEvent { Snapshot = ProtoMapper.ToProto(snapshot, "", new HashSet<string>()) });
        session.SetReviewState(new ReviewThreadsResult([], null), force: true);
        return (snapshot, checkout, "", new HashSet<string>());
    }

    /// <summary>Raised once a session's snapshot is published.</summary>
    public event Action<PullRequestSession>? SessionReady;

    /// <summary>Remembers the previous visit (for "since last review"), then records this one.</summary>
    private async Task RecordOpenedAsync(PullRequestSession session, string headSha, CancellationToken ct)
    {
        try
        {
            session.PreviousVisit = await visits.GetVisitAsync(session.Target, ct).ConfigureAwait(false);
            await visits.RecordOpenedAsync(session.Target, headSha, time.GetUtcNow(), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogVisitNotRecorded(logger, ex, session.Key);
        }
    }

    /// <summary>
    /// Loads details at once, then keeps details, threads and the pending review fresh while anyone watches, so new
    /// comments, checks and pushes show up without a reload.
    /// </summary>
    private async Task FollowAsync(PullRequestSession session)
    {
        CancellationToken ct = session.Cancellation;
        await RefreshDetailsAsync(session, ct).ConfigureAwait(false);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.FollowInterval, time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (session.SubscriberCount == 0)
            {
                continue;
            }

            if (gitHub.RateLimit is { Remaining: < 100 } limit && limit.ResetAt > time.GetUtcNow())
            {
                continue;
            }

            await RefreshDetailsAsync(session, ct).ConfigureAwait(false);
            await RefreshReviewStateAsync(session, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Best effort: a failure leaves the previous details in place.</summary>
    public async Task<bool> RefreshDetailsAsync(PullRequestSession session, CancellationToken ct)
    {
        try
        {
            session.SetDetails(await gitHub.GetPullRequestDetailsAsync(session.Key, ct).ConfigureAwait(false));
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogDetailsUnavailable(logger, ex, session.Key);
            return false;
        }
    }

    /// <summary>Re-reads threads and the pending review from GitHub; best effort.</summary>
    public async Task RefreshReviewStateAsync(PullRequestSession session, CancellationToken ct)
    {
        try
        {
            session.SetReviewState(await gitHub.GetReviewThreadsAsync(session.Key, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogThreadsUnavailable(logger, ex, session.Key);
        }
    }

    /// <summary>
    /// Loads PR data, falling back to the last cached copy when GitHub is unreachable. <paramref name="infoKnown"/> hears
    /// the pull request's head and base as soon as they arrive, before the slower calls finish.
    /// </summary>
    private async Task<(PullRequestInfo Info, string Viewer, ReviewThreadsResult ReviewState, IReadOnlySet<string> Viewed)> LoadFromGitHubAsync(
        PullRequestKey key,
        Action<PullRequestInfo> infoKnown,
        CancellationToken ct)
    {
        string cacheKey = $"pr:{key}";
        PullRequestInfo? live = null;
        try
        {
            Task<PullRequestInfo> infoTask = gitHub.GetPullRequestAsync(key, ct);
            Task<string> viewerTask = gitHub.GetViewerLoginAsync(ct);
            Task<ReviewThreadsResult> threadsTask = GetReviewStateAsync(key, ct);
            Task<IReadOnlySet<string>> viewedTask = GetViewedFilesAsync(key, ct);
            Task all = Task.WhenAll(infoTask, viewerTask, threadsTask, viewedTask);
            try
            {
                live = await infoTask.ConfigureAwait(false);
                infoKnown(live);
            }
            catch
            {
                _ = all.ContinueWith(t => t.Exception, TaskScheduler.Default);
                throw;
            }

            await all.ConfigureAwait(false);
            (PullRequestInfo info, string viewer, ReviewThreadsResult state) = (live, await viewerTask.ConfigureAwait(false), await threadsTask.ConfigureAwait(false));
            CachedPullRequest cached = new(info, viewer, [.. state.Threads]);
            await store.SetCacheAsync(cacheKey, JsonSerializer.Serialize(cached), ct).ConfigureAwait(false);
            return (info, viewer, state, await viewedTask.ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException
            || ex is GitHubApiException { StatusCode: { } status } && (int)status >= 500
            || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            string? json = await store.GetCacheAsync(cacheKey, ct).ConfigureAwait(false);
            if (json is null || JsonSerializer.Deserialize<CachedPullRequest>(json) is not { } cached)
            {
                throw;
            }

            LogUsingCachedPullRequest(logger, ex, key);

            // Viewed state isn't cached: a stale tick is worse than none. Neither is a pending review. A head and base
            // that did arrive are kept: the checkout may already be fetching them.
            return (live ?? cached.Info, cached.Viewer, new ReviewThreadsResult(cached.Threads, null), new HashSet<string>());
        }
    }

    /// <summary>Best-effort: the review works without threads (e.g. a token that can't use GraphQL).</summary>
    private async Task<ReviewThreadsResult> GetReviewStateAsync(PullRequestKey key, CancellationToken ct)
    {
        try
        {
            return await gitHub.GetReviewThreadsAsync(key, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not HttpRequestException)
        {
            LogThreadsUnavailable(logger, ex, key);
            return new ReviewThreadsResult([], null);
        }
    }

    /// <summary>Best-effort: the review works without it (e.g. a token that can't use GraphQL), just with no ticks.</summary>
    private async Task<IReadOnlySet<string>> GetViewedFilesAsync(PullRequestKey key, CancellationToken ct)
    {
        try
        {
            return await gitHub.GetViewedFilesAsync(key, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogViewedFilesUnavailable(logger, ex, key);
            return new HashSet<string>();
        }
    }

    private static void Progress(PullRequestSession session, string stage, string message) =>
        session.Publish(new PullRequestEvent { Progress = new AnalysisProgress { Stage = stage, Message = message } });

    public void Dispose()
    {
        foreach (PullRequestSession session in _sessions.Values)
        {
            session.Dispose();
        }
    }

    /// <summary>Unlike <see cref="Progress{T}"/>, reports synchronously so events keep their order.</summary>
    private sealed class InlineProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed record CachedPullRequest(PullRequestInfo Info, string Viewer, List<Domain.ReviewThread> Threads);

    [LoggerMessage(Level = LogLevel.Information, Message = "{PullRequest}: snapshot ready ({Files} files) in {Elapsed} ms")]
    private static partial void LogSnapshotReady(ILogger logger, PullRequestKey pullRequest, int files, long elapsed);

    [LoggerMessage(Level = LogLevel.Information, Message = "{PullRequest}: analysis complete in {Elapsed} ms")]
    private static partial void LogAnalysisComplete(ILogger logger, PullRequestKey pullRequest, long elapsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: couldn't read the Viewed checkboxes from GitHub")]
    private static partial void LogViewedFilesUnavailable(ILogger logger, Exception exception, PullRequestKey pullRequest);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: couldn't read review threads from GitHub")]
    private static partial void LogThreadsUnavailable(ILogger logger, Exception exception, PullRequestKey pullRequest);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: couldn't read the conversation, commits or checks from GitHub")]
    private static partial void LogDetailsUnavailable(ILogger logger, Exception exception, PullRequestKey pullRequest);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: couldn't record the visit")]
    private static partial void LogVisitNotRecorded(ILogger logger, Exception exception, PullRequestKey pullRequest);

    [LoggerMessage(Level = LogLevel.Error, Message = "{PullRequest}: analysis failed")]
    private static partial void LogAnalysisFailed(ILogger logger, Exception exception, PullRequestKey pullRequest);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: GitHub unreachable, using cached pull request")]
    private static partial void LogUsingCachedPullRequest(ILogger logger, Exception exception, PullRequestKey pullRequest);
}
