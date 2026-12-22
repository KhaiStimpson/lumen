using Avalonia.Headless.XUnit;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>What is on screen stays what was asked for last, whatever order the engine answers in.</summary>
public sealed class LateReplyTests
{
    [AvaloniaFact]
    public async Task AnOlderCommitsChangesDoNotReplaceTheSelectedOnes()
    {
        TaskCompletionSource slow = new();
        (PullRequestViewModel pr, HeldReviewSource held) = await OpenAsync();
        CommitViewModel first = pr.Commits[0];
        CommitViewModel second = pr.Commits[1];
        held.Hold = (method, args) => method == nameof(IReviewSource.GetDiffRangeAsync) && ((GetDiffRangeRequest)args[0]!).Range.ToSha == first.Model.Sha ? slow.Task : null;

        Task older = pr.SelectCommitAsync(first, extend: false);
        await pr.SelectCommitAsync(second, extend: false);
        slow.SetResult();
        await older;

        Assert.Equal(second.Model.Sha, pr.Scope!.ToSha);
    }

    [AvaloniaFact]
    public async Task ShowingAllChangesIsNotUndoneByACommitStillLoading()
    {
        TaskCompletionSource slow = new();
        (PullRequestViewModel pr, HeldReviewSource held) = await OpenAsync();
        await pr.SelectCommitAsync(pr.Commits[1], extend: false);
        held.Hold = (method, _) => method == nameof(IReviewSource.GetDiffRangeAsync) ? slow.Task : null;

        Task older = pr.SelectCommitAsync(pr.Commits[0], extend: false);
        await pr.ClearScopeAsync();
        slow.SetResult();
        await older;

        Assert.Null(pr.Scope);
    }

    [AvaloniaFact]
    public async Task TurningSinceMyLastLookOffWhileItLoadsLeavesItOff()
    {
        TaskCompletionSource slow = new();
        (PullRequestViewModel pr, HeldReviewSource held) = await OpenAsync();
        held.Hold = (method, _) => method == nameof(IReviewSource.GetSinceLastLookAsync) ? slow.Task : null;

        pr.Slices.ShowSinceLastLook = true;
        pr.Slices.ShowSinceLastLook = false;
        slow.SetResult();
        await Fixture.PumpAsync(10);

        Assert.Equal("", pr.Slices.SinceLookLabel);
        Assert.Null(pr.Scope);
    }

    [AvaloniaFact]
    public async Task PeekingInACommitDoesNotCacheTheWholePullRequestsDiffForIt()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        await Fixture.WaitUntilAsync(() => pr.HasDetails);
        await pr.SelectCommitAsync(pr.Commits[0], extend: false);
        string other = pr.Files.First(f => source.DiffRequests.All(r => r.Path != f.Path)).Path;

        await pr.PeekDocumentAsync(new SymbolLocation { Path = other, Side = CodeSide.Head, Line = 1, Column = 1 });

        Assert.All(source.DiffRequests.Where(r => r.Path == other), r => Assert.Equal(pr.Scope!.ToSha, r.Range?.ToSha));
    }

    private static async Task<(PullRequestViewModel PullRequest, HeldReviewSource Held)> OpenAsync()
    {
        (IReviewSource source, HeldReviewSource held) = HeldReviewSource.Around(Fixture.CreateSource());
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        await Fixture.WaitUntilAsync(() => pr.HasDetails);
        return (pr, held);
    }
}
