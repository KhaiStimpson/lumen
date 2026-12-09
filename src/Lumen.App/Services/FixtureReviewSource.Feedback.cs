using Google.Protobuf;
using Lumen.Contracts;

namespace Lumen.App.Services;

/// <summary>
/// The Feedback view against the fixture: which threads later commits changed (thread-changes.json when the recording
/// has it, else worked out from commits.json and the diffs) and requesting reviewers. Nothing leaves the machine.
/// </summary>
public sealed partial class FixtureReviewSource
{
    private readonly Dictionary<string, FileDiff> _rangeDiffs = new(StringComparer.Ordinal);
    private ThreadChanges? _recordedChanges;

    /// <summary>Every reviewer request, so tests can see who was asked.</summary>
    public List<RequestReviewersRequest> ReviewerRequests { get; } = [];

    /// <summary>Set to make RequestReviewers fail as GitHub does for someone without write access.</summary>
    public bool DenyReviewerRequests { get; set; }

    /// <summary>Set to make the steps after a submitted review fail (the review still posts).</summary>
    public string? FollowUpFailure { get; set; }

    /// <summary>How many times the app asked for thread changes.</summary>
    public int ThreadChangeRequests { get; private set; }

    private void LoadFeedback(string directory, JsonParser parser)
    {
        string changes = Path.Combine(directory, "thread-changes.json");
        if (File.Exists(changes))
        {
            _recordedChanges = parser.Parse<ThreadChanges>(File.ReadAllText(changes));
        }

        string ranges = Path.Combine(directory, "range-diffs.jsonl");
        if (File.Exists(ranges))
        {
            foreach (FileDiff diff in File.ReadAllLines(ranges).Where(l => l.Length > 0).Select(parser.Parse<FileDiff>))
            {
                _rangeDiffs[diff.Path] = diff;
            }
        }
    }

    public Task<ThreadChanges> GetThreadChangesAsync(PullRequestRef pullRequest, CancellationToken cancellationToken)
    {
        ThreadChangeRequests++;
        ThreadChanges reply = new ThreadChanges { HeadSha = _details.HeadSha };
        lock (_threads)
        {
            foreach (ReviewThread thread in _threads)
            {
                reply.Changes.Add(_recordedChanges?.Changes.FirstOrDefault(c => c.ThreadId == thread.Id)?.Clone() ?? WorkOut(thread));
            }
        }

        return Task.FromResult(reply);
    }

    /// <summary>
    /// Without a recording: the thread's file was changed by a commit after the one it was written on (commits.json);
    /// the lines are the head's around it, as context.
    /// </summary>
    private ThreadChange WorkOut(ReviewThread thread)
    {
        List<string> order = _details.Commits.Select(c => c.Sha).ToList();
        int from = order.IndexOf(thread.OriginalCommitSha);
        List<string> later = from < 0 ? [] : order.Skip(from + 1).Where(sha => _commitFiles.GetValueOrDefault(sha)?.Contains(thread.Path) == true).ToList();
        ThreadChange change = new ThreadChange { ThreadId = thread.Id, Changed = later.Count > 0 };
        if (later.Count > 0)
        {
            change.CommitSha = later[0];
            change.CommitHeadline = _details.Commits.First(c => c.Sha == later[0]).Headline;
        }

        int line = thread.Line > 0 ? thread.Line : thread.OriginalLine;
        if (_diffs.TryGetValue(thread.Path, out FileDiff? diff))
        {
            change.Lines.AddRange(diff.Hunks.SelectMany(h => h.Lines)
                .Where(l => l.Kind != DiffLineKind.Removed && Math.Abs(l.NewNumber - line) <= 1)
                .Select(l => new DiffLine { Kind = DiffLineKind.Context, OldNumber = l.NewNumber, NewNumber = l.NewNumber, Text = l.Text }));
        }

        return change;
    }

    public Task<RequestReviewersReply> RequestReviewersAsync(PullRequestRef pullRequest, IReadOnlyList<string> logins, CancellationToken cancellationToken)
    {
        if (DenyReviewerRequests)
        {
            return Task.FromException<RequestReviewersReply>(new Grpc.Core.RpcException(new Grpc.Core.Status(
                Grpc.Core.StatusCode.PermissionDenied, "You need write access to contoso/ledger-sync to request reviewers.")));
        }

        ReviewerRequests.Add(new RequestReviewersRequest { PullRequest = pullRequest.Clone(), Logins = { logins } });
        MarkRequested(logins);
        return Task.FromResult(new RequestReviewersReply { Reviewers = { _details.Reviewers.Select(r => r.Clone()) } });
    }

    /// <summary>Like GitHub: a re-requested reviewer shows as requested again; their earlier review stays on the timeline.</summary>
    private void MarkRequested(IEnumerable<string> logins)
    {
        foreach (string login in logins)
        {
            if (_details.Reviewers.FirstOrDefault(r => string.Equals(r.Login, login, StringComparison.OrdinalIgnoreCase)) is { } reviewer)
            {
                reviewer.IsRequested = true;
                reviewer.HasVerdict = false;
                reviewer.Verdict = ReviewVerdict.Commented;
            }
            else
            {
                _details.Reviewers.Add(new Reviewer { Login = login, IsRequested = true });
            }
        }
    }
}
