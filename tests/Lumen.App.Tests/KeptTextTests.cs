using Avalonia.Headless.XUnit;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>What the reviewer has typed survives a reload and a failed save.</summary>
public sealed class KeptTextTests
{
    [AvaloniaFact]
    public async Task AnUnsentCommentAndReplyAreStillThereAfterAReload()
    {
        PullRequestViewModel pr = await OpenAsync();
        await pr.SelectFileAsync(pr.Files.Single(f => f.Path == Fixture.TopPointPath));
        DiffRow row = pr.CurrentDiff!.Rows.First(r => r.NewNumber > 0);
        pr.StartLineComment(LineSide.Right, row.NewNumber)!.Body = "Half a thought";
        ThreadViewModel thread = pr.Threads[0];
        thread.ReplyDraft = "Half a reply";

        await ReloadAsync(pr);

        CommentDraftViewModel kept = Assert.Single(pr.Drafts);
        Assert.Equal((Fixture.TopPointPath, row.NewNumber, "Half a thought"), (kept.Path, kept.Line, kept.Body));
        Assert.Equal("Half a reply", pr.Threads.Single(t => t.Id == thread.Id).ReplyDraft);
    }

    [AvaloniaFact]
    public async Task AnUnsentCommentWhoseLineIsGoneMovesToTheConversation()
    {
        PullRequestViewModel pr = await OpenAsync();
        pr.Drafts.Add(new CommentDraftViewModel("draft:gone", Fixture.TopPointPath, LineSide.Right, 9999, null, "gone();") { Body = "Half a thought" });

        await ReloadAsync(pr);

        Assert.Empty(pr.Drafts);
        Assert.Contains("Half a thought", pr.IssueCommentDraft, StringComparison.Ordinal);
        Assert.Contains($"{Fixture.TopPointPath} line 9999", pr.IssueCommentDraft, StringComparison.Ordinal);
        Assert.Contains("Conversation", pr.Toast, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task AnUnsentCommentOnARemovedLineFollowsThatLine()
    {
        (IReviewSource source, HeldReviewSource held) = HeldReviewSource.Around(Fixture.CreateSource());
        PullRequestViewModel pr = await OpenAsync(source);
        await pr.SelectFileAsync(pr.Files.First(f => f.Model.Deletions > 0));
        await Fixture.WaitUntilAsync(() => pr.CurrentDiff is not null);
        int removed = pr.CurrentDiff!.Rows.First(r => r.Kind == DiffRowKind.Removed).OldNumber;
        pr.StartLineComment(LineSide.Left, removed)!.Body = "Why drop this?";
        held.Change = (_, reply) => reply is FileDiff diff ? OneLineLower(diff) : reply;

        await ReloadAsync(pr);

        CommentDraftViewModel kept = Assert.Single(pr.Drafts);
        Assert.Equal((LineSide.Left, removed + 1, "Why drop this?"), (kept.Side, kept.Line, kept.Body));
        Assert.False(kept.CanSuggest);
    }

    [AvaloniaFact]
    public async Task APathThatCouldNotBeSavedStaysInTheBox()
    {
        (IReviewSource source, HeldReviewSource held) = HeldReviewSource.Around(Fixture.CreateSource());
        ReviewSettingsViewModel settings = new(source);
        await settings.LoadAsync(null);
        held.Hold = (method, _) => method == nameof(IReviewSource.UpdateReviewSettingsAsync)
            ? Task.FromException(new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "disk full")))
            : null;
        settings.NewMechanicalPath = "gen/**";

        await settings.AddMechanicalPathCommand.ExecuteAsync(null);

        Assert.Equal("gen/**", settings.NewMechanicalPath);
        Assert.Empty(settings.MechanicalPaths);
    }

    private static async Task<PullRequestViewModel> OpenAsync(IReviewSource? source = null)
    {
        PullRequestViewModel pr = await Fixture.LoadAsync(source ?? Fixture.CreateSource());
        await Fixture.WaitUntilAsync(() => pr.HasDetails && pr.Threads.Count > 0);
        return pr;
    }

    /// <summary>The diff after the base gained a line above the change.</summary>
    private static FileDiff OneLineLower(FileDiff diff)
    {
        FileDiff moved = diff.Clone();
        foreach (DiffLine line in moved.Hunks.SelectMany(h => h.Lines).Where(l => l.OldNumber > 0))
        {
            line.OldNumber++;
        }

        return moved;
    }

    private static async Task ReloadAsync(PullRequestViewModel pr)
    {
        await pr.ReanalyseCommand.ExecuteAsync(null);
        await Fixture.WaitUntilAsync(() => !pr.IsAnalysing && pr.Threads.Count > 0);
        await Fixture.PumpAsync(10);
    }
}
