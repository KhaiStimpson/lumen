using System.Collections.Concurrent;
using System.Threading.Channels;
using Lumen.Contracts;
using Lumen.Domain;

namespace Lumen.Engine.Sessions;

/// <summary>
/// One pull request being analysed. Keeps an append-only event log so any number of clients can attach at any
/// time and receive a full replay followed by live events.
/// </summary>
public sealed class PullRequestSession : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<PullRequestEvent> _log = [];
    private readonly List<Channel<PullRequestEvent>> _subscribers = [];
    private readonly CancellationTokenSource _cts = new();

    private readonly TimeProvider _time;
    private DateTimeOffset _lastUsed;
    private bool _closed;

    public PullRequestSession(ReviewTarget target, TimeProvider time)
    {
        Target = target;
        Key = KeyOf(target);
        _time = time;
        _lastUsed = time.GetUtcNow();
    }

    public static PullRequestKey KeyOf(ReviewTarget target) => target switch
    {
        PullRequestTarget pr => pr.PullRequest,
        LocalBranchTarget local => local.SyntheticKey,
        _ => throw new ArgumentException("Unknown review target.", nameof(target)),
    };

    /// <summary>What is being reviewed. Local sessions carry a synthetic <see cref="Key"/> (owner "local").</summary>
    public ReviewTarget Target { get; }

    public PullRequestKey Key { get; }

    public Domain.PullRequestSnapshot? Snapshot { get; private set; }

    public IPullRequestCheckout? Checkout { get; private set; }

    /// <summary>The head commit's triage; null until computed, or when it could not be.</summary>
    public TriageResult? Triage { get; private set; }

    /// <summary>Feature slices; null until computed (or when slicing fell back).</summary>
    public SliceResult? Slices { get; internal set; }

    /// <summary>Fingerprints of each unit's normalised changed lines, by unit.</summary>
    public IReadOnlyDictionary<string, Domain.UnitFingerprint> Units { get; internal set; } = new Dictionary<string, Domain.UnitFingerprint>(StringComparer.Ordinal);

    /// <summary>The last slicing run (result, step times), fallbacks included, for the anonymized slicing report.</summary>
    internal Review.SlicingRun? SliceRun { get; set; }

    /// <summary>The code workspace for symbol answers; null until the snapshot is published.</summary>
    public Symbols.SymbolSource? Symbols { get; private set; }

    /// <summary>Red flags at this head.</summary>
    public IReadOnlyList<Domain.RedFlag> Flags { get; internal set; } = [];

    public bool IsFinished { get; private set; }

    public bool HasFailed { get; private set; }

    public CancellationToken Cancellation => _cts.Token;

    internal Task? Completion { get; set; }

    public string ViewerLogin { get; internal set; } = "";

    /// <summary>Description, conversation, commits and checks; null until loaded (best effort, after the snapshot).</summary>
    public Domain.PullRequestDetails? Details { get; private set; }

    public IReadOnlyList<Domain.ReviewThread> Threads { get; private set; } = [];

    public Domain.PendingReview? PendingReview { get; private set; }

    /// <summary>The visit recorded before this session opened the pull request (for "since last review").</summary>
    public PullRequestVisit? PreviousVisit { get; internal set; }

    /// <summary>What the review was when it was last let go; null when it is new.</summary>
    internal ClosedReview? Resumed { get; init; }

    /// <summary>A call about a review no longer loaded started it, not someone opening it; until someone does.</summary>
    internal bool StartedByCall { get; set; }

    /// <summary>A commit newer than the one last looked at, loaded for a call: it counts as opened once someone opens the review.</summary>
    internal string? UnseenHead { get; set; }

    /// <summary>Serialises pending-review changes, so two comments can't each start a review.</summary>
    internal SemaphoreSlim ReviewGate { get; } = new(1, 1);

    internal ConcurrentDictionary<(string From, string To, bool IgnoreWhitespace), DiffRangeResult> Ranges { get; } = new();

    internal ConcurrentDictionary<string, ChangedFile> WhitespaceDiffs { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether each review thread's lines changed since it was written, by head and thread id.</summary>
    internal ConcurrentDictionary<(string Head, string ThreadId), ThreadChange> ThreadChanges { get; } = new();

    public int SubscriberCount
    {
        get
        {
            lock (_gate)
            {
                return _subscribers.Count;
            }
        }
    }

    /// <summary>When it was last watched or asked about; null while someone is watching.</summary>
    internal DateTimeOffset? IdleSince
    {
        get
        {
            lock (_gate)
            {
                return _subscribers.Count > 0 ? null : _lastUsed;
            }
        }
    }

    /// <summary>Notes that someone asked about the review.</summary>
    internal void Touch()
    {
        lock (_gate)
        {
            _lastUsed = _time.GetUtcNow();
        }
    }

    internal void SetSymbols(Symbols.SymbolSource symbols)
    {
        lock (_gate)
        {
            Symbols = symbols;
            if (!_closed)
            {
                return;
            }
        }

        symbols.Dispose();
    }

    /// <summary>
    /// Lets go of what can be read from the repository again: the workspaces, and the diffs made
    /// on request. The diff, slices, marks and events stay. False when there was nothing large.
    /// </summary>
    internal bool ReleaseCode()
    {
        bool released = Symbols?.Release() ?? false;

        // A running analysis keeps what it has made until it is done.
        if (!IsFinished)
        {
            return released;
        }

        Ranges.Clear();
        WhitespaceDiffs.Clear();
        ThreadChanges.Clear();
        return released;
    }

    /// <summary>Replaces details and publishes what changed (timeline, checks, a new head).</summary>
    internal void SetDetails(Domain.PullRequestDetails details)
    {
        Domain.PullRequestDetails? previous;
        lock (_gate)
        {
            previous = Details;
            Details = details;
        }

        if (previous is null || !previous.Timeline.Select(t => (t.Id, t.Body)).SequenceEqual(details.Timeline.Select(t => (t.Id, t.Body))))
        {
            TimelineUpdated timeline = new();
            timeline.Timeline.AddRange(details.Timeline.Select(Mapping.ProtoMapper.ToProto));
            Publish(new PullRequestEvent { TimelineUpdated = timeline });
        }

        if (previous is null || !previous.Checks.SequenceEqual(details.Checks))
        {
            ChecksUpdated checks = new() { HeadSha = details.HeadSha };
            checks.Checks.AddRange(details.Checks.Select(Mapping.ProtoMapper.ToProto));
            Publish(new PullRequestEvent { ChecksUpdated = checks });
        }

        if (Snapshot is { } snapshot && details.HeadSha.Length > 0
            && !string.Equals(details.HeadSha, snapshot.HeadSha, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(previous?.HeadSha, details.HeadSha, StringComparison.OrdinalIgnoreCase))
        {
            Publish(new PullRequestEvent { HeadChanged = new HeadChanged { OldSha = snapshot.HeadSha, NewSha = details.HeadSha } });
        }
    }

    /// <summary>Replaces threads and the pending review; publishes only what changed.</summary>
    internal void SetReviewState(ReviewThreadsResult state, bool force = false)
    {
        bool threadsChanged, pendingChanged;
        lock (_gate)
        {
            threadsChanged = force || !SameThreads(Threads, state.Threads);
            pendingChanged = force || !SamePending(PendingReview, state.PendingReview);
            Threads = state.Threads;
            PendingReview = state.PendingReview;
        }

        if (threadsChanged)
        {
            // The viewer's own pending threads are included: they show inline, marked pending, as on github.com.
            Publish(new PullRequestEvent { ThreadsUpdated = Mapping.ProtoMapper.ToProto(state.Threads) });
        }

        if (pendingChanged)
        {
            Publish(new PullRequestEvent { PendingReviewUpdated = Mapping.ProtoMapper.ToProto(state.PendingReview) });
        }
    }

    private static bool SameThreads(IReadOnlyList<Domain.ReviewThread> a, IReadOnlyList<Domain.ReviewThread> b) =>
        a.Count == b.Count && a.Zip(b).All(p =>
            p.First.Id == p.Second.Id && p.First.IsResolved == p.Second.IsResolved && p.First.IsOutdated == p.Second.IsOutdated
            && p.First.Line == p.Second.Line && p.First.Comments.Select(c => (c.Id, c.Body, c.IsPending)).SequenceEqual(p.Second.Comments.Select(c => (c.Id, c.Body, c.IsPending))));

    private static bool SamePending(Domain.PendingReview? a, Domain.PendingReview? b) =>
        (a is null && b is null) || (a is not null && b is not null && a.Id == b.Id && a.Body == b.Body
            && a.Comments.Select(c => (c.Id, c.Body)).SequenceEqual(b.Comments.Select(c => (c.Id, c.Body))));

    internal void SetSnapshot(Domain.PullRequestSnapshot snapshot, IPullRequestCheckout checkout)
    {
        Snapshot = snapshot;
        Checkout = checkout;
    }

    internal void SetTriage(TriageResult? triage) => Triage = triage;

    internal void MarkFinished(bool failed)
    {
        IsFinished = true;
        HasFailed = failed;
    }

    /// <summary>Sends an event to whoever is watching and, unless <paramref name="replay"/> is false, to whoever comes later.</summary>
    public void Publish(PullRequestEvent evt, bool replay = true)
    {
        lock (_gate)
        {
            if (replay)
            {
                if (ReplacesEarlier(evt.EventCase))
                {
                    _log.RemoveAll(e => e.EventCase == evt.EventCase);
                }

                _log.Add(evt);
            }

            foreach (Channel<PullRequestEvent> subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(evt);
            }
        }
    }

    /// <summary>These carry the whole of what they tell, and a review watched all day gets many: only the last is replayed.</summary>
    private static bool ReplacesEarlier(PullRequestEvent.EventOneofCase kind) => kind
        is PullRequestEvent.EventOneofCase.TimelineUpdated
        or PullRequestEvent.EventOneofCase.ChecksUpdated
        or PullRequestEvent.EventOneofCase.ThreadsUpdated
        or PullRequestEvent.EventOneofCase.PendingReviewUpdated
        or PullRequestEvent.EventOneofCase.MarksUpdated
        or PullRequestEvent.EventOneofCase.SymbolsReady;

    /// <summary>Replays everything published so far, then streams live events until cancelled.</summary>
    public IAsyncEnumerable<PullRequestEvent> SubscribeAsync(CancellationToken cancellationToken)
    {
        Channel<PullRequestEvent> channel = Channel.CreateUnbounded<PullRequestEvent>(new UnboundedChannelOptions { SingleReader = true });
        lock (_gate)
        {
            foreach (PullRequestEvent evt in _log)
            {
                channel.Writer.TryWrite(evt);
            }

            _subscribers.Add(channel);
        }

        return ReadAsync(channel, cancellationToken);
    }

    private async IAsyncEnumerable<PullRequestEvent> ReadAsync(
        Channel<PullRequestEvent> channel,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        try
        {
            await foreach (PullRequestEvent evt in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return evt;
            }
        }
        finally
        {
            lock (_gate)
            {
                _subscribers.Remove(channel);
                _lastUsed = _time.GetUtcNow();
            }
        }
    }

    /// <summary>Stops the review for good: it is replaced or no longer kept. Calls that still hold it can finish.</summary>
    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
        }

        _cts.Cancel();
        Symbols?.Dispose();
        ReleaseCode();
    }

    public void Dispose()
    {
        Close();
        _cts.Dispose();
        ReviewGate.Dispose();
    }
}
