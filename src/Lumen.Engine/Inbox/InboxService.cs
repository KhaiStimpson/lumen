using System.Threading.Channels;
using Google.Protobuf.WellKnownTypes;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Mapping;
using Lumen.GitHub;

namespace Lumen.Engine.Inbox;

/// <summary>
/// The start screen: pull requests awaiting the viewer's review, their own open pull requests, and open
/// pull requests in watched repositories, fetched with one GraphQL round trip. Polled every two minutes while anyone
/// watches, and on demand (the app asks on focus). Backs off when GitHub's rate limit runs low.
/// </summary>
public sealed partial class InboxService(
    IGitHubClient gitHub,
    IPullRequestVisitStore visits,
    EngineSettingsStore settings,
    Review.ReviewProgressReader progress,
    TimeProvider time,
    ILogger<InboxService> logger) : IDisposable
{
    public const string ReviewRequested = "review-requested";
    public const string Mine = "mine";
    public const string Watched = "watched";

    /// <summary>Below this many requests left, polling waits for the reset (asking on demand still works).</summary>
    private const int RateLimitFloor = 200;

    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _fetchGate = new(1, 1);
    private readonly Lock _gate = new();
    private readonly List<Channel<Contracts.Inbox>> _watchers = [];
    private readonly CancellationTokenSource _lifetime = new();
    private Contracts.Inbox? _last;
    private DateTimeOffset _lastAt;
    private Task? _poller;

    /// <summary>GitHub returns the first 50 of each search, so the order decides which ones are missing.</summary>
    private const string NewestFirst = " sort:updated-desc";

    public static IReadOnlyList<InboxQuery> QueriesFor(IReadOnlyList<string> watched)
    {
        List<InboxQuery> queries =
        [
            new(ReviewRequested, "is:open is:pr archived:false review-requested:@me" + NewestFirst),
            new(Mine, "is:open is:pr archived:false author:@me" + NewestFirst),
        ];
        List<string> repos = watched.Where(IsRepository).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (repos.Count > 0)
        {
            queries.Add(new(Watched, "is:open is:pr archived:false " + string.Join(' ', repos.Select(r => $"repo:{r}")) + NewestFirst));
        }

        return queries;
    }

    public static bool IsRepository(string value)
    {
        string[] parts = value.Trim().Split('/');
        return parts.Length == 2 && parts.All(p => p.Length > 0 && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));
    }

    public async Task<Contracts.Inbox> GetAsync(bool refresh, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (!refresh && _last is not null && time.GetUtcNow() - _lastAt < Fresh)
            {
                return _last;
            }
        }

        return await FetchAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The current inbox, then each refresh, until cancelled.</summary>
    public async IAsyncEnumerable<Contracts.Inbox> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        Channel<Contracts.Inbox> channel = Channel.CreateBounded<Contracts.Inbox>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        lock (_gate)
        {
            _watchers.Add(channel);
            _poller ??= Task.Run(() => PollAsync(_lifetime.Token), CancellationToken.None);
        }

        try
        {
            yield return await GetAsync(refresh: false, cancellationToken).ConfigureAwait(false);
            await foreach (Contracts.Inbox inbox in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return inbox;
            }
        }
        finally
        {
            lock (_gate)
            {
                _watchers.Remove(channel);
            }
        }
    }

    public InboxSettings GetSettings()
    {
        InboxSettings reply = new();
        reply.WatchedRepositories.AddRange(settings.Current.Inbox.WatchedRepositories);
        reply.SavedViews.AddRange(settings.Current.Inbox.SavedViews.Select(v => new SavedInboxView { Name = v.Name, Query = v.Query }));
        return reply;
    }

    /// <summary>Replaces the watched repositories and the saved views; callers send both.</summary>
    /// <exception cref="ArgumentException">An entry isn't "owner/name", or a saved view has no name or a duplicate one.</exception>
    public InboxSettings UpdateSettings(InboxSettings changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        List<string> repos = changes.WatchedRepositories.Select(r => r.Trim()).Where(r => r.Length > 0).ToList();
        if (repos.FirstOrDefault(r => !IsRepository(r)) is { } bad)
        {
            throw new ArgumentException($"'{bad}' isn't a repository; use owner/name.", nameof(changes));
        }

        List<SavedInboxViewPreference> views = changes.SavedViews.Select(v => new SavedInboxViewPreference(v.Name.Trim(), v.Query.Trim())).ToList();
        if (views.Any(v => v.Name.Length == 0))
        {
            throw new ArgumentException("A saved view needs a name.", nameof(changes));
        }

        if (views.GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"There is already a saved view called '{twice.Key}'.", nameof(changes));
        }

        bool watchedChanged = !repos.Distinct(StringComparer.OrdinalIgnoreCase).SequenceEqual(settings.Current.Inbox.WatchedRepositories, StringComparer.OrdinalIgnoreCase);
        settings.Update(current => current with
        {
            Inbox = current.Inbox with { WatchedRepositories = [.. repos.Distinct(StringComparer.OrdinalIgnoreCase)], SavedViews = views },
        });

        if (!watchedChanged)
        {
            return GetSettings();
        }

        // The watched section changes at once for anyone looking.
        _ = Task.Run(() => FetchAsync(_lifetime.Token), CancellationToken.None);
        return GetSettings();
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TimeSpan interval = TimeSpan.FromSeconds(Math.Max(5, settings.Current.Inbox.PollSeconds));
            try
            {
                await Task.Delay(interval, time, cancellationToken).ConfigureAwait(false);
                bool anyone;
                lock (_gate)
                {
                    anyone = _watchers.Count > 0;
                }

                if (!anyone)
                {
                    continue;
                }

                if (gitHub.RateLimit is { } limit && limit.Remaining < RateLimitFloor && limit.ResetAt > time.GetUtcNow())
                {
                    LogRateLimited(logger, limit.Remaining, limit.ResetAt);
                    continue;
                }

                await FetchAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // A failed poll is logged and retried on the next tick.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPollFailed(logger, ex);
            }
        }
    }

    private async Task<Contracts.Inbox> FetchAsync(CancellationToken cancellationToken)
    {
        await _fetchGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            IReadOnlyList<string> watched = settings.Current.Inbox.WatchedRepositories;
            Contracts.Inbox inbox;
            try
            {
                InboxSearchResult result = await gitHub.SearchInboxAsync(QueriesFor(watched), cancellationToken).ConfigureAwait(false);
                Dictionary<PullRequestKey, PullRequestVisit> opened = (await visits.GetVisitsAsync(cancellationToken).ConfigureAwait(false)).Values
                    .Where(v => v.Target is PullRequestTarget)
                    .ToDictionary(v => ((PullRequestTarget)v.Target).PullRequest);
                inbox = Build(result, opened, watched.Count > 0);
                await AddProgressAsync(inbox, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is GitHubApiException or GitHubAuthenticationException or HttpRequestException)
            {
                LogFetchFailed(logger, ex);
                inbox = _last?.Clone() ?? EmptyInbox(watched.Count > 0);
                inbox.Error = ex.Message;
                inbox.IsAuthenticationError = ex is GitHubAuthenticationException or GitHubApiException { StatusCode: System.Net.HttpStatusCode.Unauthorized };
            }

            Publish(inbox);
            return inbox;
        }
        finally
        {
            _fetchGate.Release();
        }
    }

    private void Publish(Contracts.Inbox inbox)
    {
        lock (_gate)
        {
            if (inbox.Error.Length == 0)
            {
                _last = inbox;
                _lastAt = time.GetUtcNow();
            }

            foreach (Channel<Contracts.Inbox> watcher in _watchers)
            {
                watcher.Writer.TryWrite(inbox);
            }
        }
    }

    private Contracts.Inbox EmptyInbox(bool watching)
    {
        Contracts.Inbox inbox = new() { FetchedAt = Timestamp.FromDateTimeOffset(time.GetUtcNow()) };
        inbox.Sections.Add(Section(ReviewRequested, [], new Dictionary<PullRequestKey, PullRequestVisit>(), []));
        inbox.Sections.Add(Section(Mine, [], new Dictionary<PullRequestKey, PullRequestVisit>(), []));
        inbox.Sections.Add(Section(Watched, [], new Dictionary<PullRequestKey, PullRequestVisit>(), [], watching));
        return inbox;
    }

    private Contracts.Inbox Build(InboxSearchResult result, IReadOnlyDictionary<PullRequestKey, PullRequestVisit> opened, bool watching)
    {
        Contracts.Inbox inbox = new()
        {
            ViewerLogin = result.ViewerLogin,
            FetchedAt = Timestamp.FromDateTimeOffset(time.GetUtcNow()),
        };

        // A pull request shows once: review requests first, then the viewer's own, then the rest of the watched repositories.
        HashSet<PullRequestKey> shown = new();
        foreach (string id in new[] { ReviewRequested, Mine, Watched })
        {
            IReadOnlyList<Domain.InboxItem> items = result.Results.GetValueOrDefault(id) ?? [];
            inbox.Sections.Add(Section(id, items, opened, shown, watching));
        }

        return inbox;
    }

    private static InboxSection Section(
        string id,
        IReadOnlyList<Domain.InboxItem> items,
        IReadOnlyDictionary<PullRequestKey, PullRequestVisit> opened,
        HashSet<PullRequestKey> shown,
        bool watching = true)
    {
        InboxSection section = new()
        {
            Id = id,
            Title = id switch
            {
                ReviewRequested => "Review requested",
                Mine => "My open pull requests",
                _ => "Watched repositories",
            },
        };

        foreach (Domain.InboxItem item in items.OrderByDescending(i => i.UpdatedAt))
        {
            if (!shown.Add(item.Key))
            {
                continue;
            }

            PullRequestVisit? visit = opened.GetValueOrDefault(item.Key);
            Contracts.InboxItem proto = ProtoMapper.ToProto(item);
            proto.IsNew = visit?.LastOpenedAt is null;
            proto.Unread = visit?.LastOpenedAt is not { } at || item.UpdatedAt > at;
            section.Items.Add(proto);
        }

        if (section.Items.Count == 0)
        {
            section.Detail = id switch
            {
                ReviewRequested => "Nothing is waiting for your review.",
                Mine => "You have no open pull requests.",
                _ when !watching => "Add repositories to watch in Settings → Inbox.",
                _ => "No other open pull requests in the repositories you watch.",
            };
        }

        return section;
    }

    /// <summary>"4,212 changed" alone until analysed; then the to-read figure (marked out of date if the head moved) and slices.</summary>
    private async Task AddProgressAsync(Contracts.Inbox inbox, CancellationToken cancellationToken)
    {
        foreach (Contracts.InboxItem item in inbox.Sections.SelectMany(s => s.Items))
        {
            try
            {
                PullRequestKey key = ProtoMapper.ToKey(item.PullRequest);
                item.Progress = await progress.ReadAsync(new PullRequestTarget(key), item.HeadSha, item.Additions + item.Deletions, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Progress is a hint on the inbox row; the row stays without it.
                LogProgressUnavailable(logger, ex);
                item.Progress = new ReviewProgress { ChangedLines = item.Additions + item.Deletions };
            }
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        _fetchGate.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inbox: couldn't reach GitHub")]
    private static partial void LogFetchFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Inbox: couldn't read a row's review progress")]
    private static partial void LogProgressUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Inbox: poll failed")]
    private static partial void LogPollFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inbox: {Remaining} GitHub requests left until {Reset}; skipping the poll")]
    private static partial void LogRateLimited(ILogger logger, int remaining, DateTimeOffset reset);
}
