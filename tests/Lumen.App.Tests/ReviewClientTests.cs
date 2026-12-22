using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;
using Lumen.App.Diff;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Comment anywhere, threads and submitting a review in the real window.</summary>
public sealed class ReviewClientTests
{
    private const string ProgramPath = "src/Shop.Web/Program.cs";
    private const string ImporterPath = "src/Shop.Web/Services/LegacyCsvImporter.cs";

    private static async Task OpenFileAsync(AppSession session, string path)
    {
        await session.PullRequest.SelectFileAsync(session.PullRequest.Files.Single(f => f.Path == path));
        await Fixture.PumpAsync(5);
    }

    [AvaloniaFact]
    public async Task ClickingTheGutterOpensAComposerThatCtrlEnterAddsToTheReview()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        await OpenFileAsync(session, ProgramPath);
        DiffEditor editor = session.Find<DiffEditor>("Editor");

        // Line 67 (added) in the gutter.
        int documentLine = editor.Diff!.DocumentLineForNewLine(67)!.Value;
        await editor.RevealDocumentLineAsync(documentLine, null);
        await Fixture.PumpAsync(5);
        editor.TextView.EnsureVisualLines();
        VisualLine visual = editor.TextView.GetVisualLine(documentLine)!;
        DiffGutterMargin gutter = editor.GetVisualDescendants().OfType<DiffGutterMargin>().Single();
        Point at = gutter.TranslatePoint(new Point(9, visual.VisualTop - editor.TextView.VerticalOffset + 4), session.Window)!.Value;
        session.Window.MouseMove(at);
        session.Window.MouseDown(at, MouseButton.Left);
        session.Window.MouseUp(at, MouseButton.Left);
        await Fixture.PumpAsync(10);

        CommentDraftViewModel draft = Assert.Single(pr.Drafts);
        Assert.Equal((ProgramPath, LineSide.Right, 67, (int?)null), (draft.Path, draft.Side, draft.Line, draft.StartLine));
        DraftCardView card = session.Window.GetVisualDescendants().OfType<DraftCardView>().Single();
        Assert.Same(card.ComposerBox, session.Window.FocusManager?.GetFocusedElement());

        session.Window.KeyTextInput("Scoped is right here.");
        await Fixture.PumpAsync();
        session.Capture("25-comment-draft.png");
        await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Control);
        await Fixture.WaitUntilAsync(() => pr.PendingComments.Count == 1);

        Assert.Empty(pr.Drafts);
        Assert.Empty(session.Source.PostedComments);
        Assert.Equal("Scoped is right here.", session.Source.Pending.Comments.Single().Body);
        Assert.Equal("Review · 1 pending", pr.TrayLabel);
        Assert.StartsWith("Added to your review", session.Toasts.Last, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task ShiftClickDoesNotExtendFromALineClickedInAnotherFile()
    {
        await using AppSession session = await AppSession.OpenAsync();
        DiffEditor editor = session.Find<DiffEditor>("Editor");
        List<LineCommentRequest> requests = [];
        editor.LineCommentRequested += (_, request) => requests.Add(request);
        await OpenFileAsync(session, ProgramPath);
        await ClickGutterAsync(session, editor, 67, RawInputModifiers.None);

        await OpenFileAsync(session, Fixture.TopPointPath);
        int line = editor.Diff!.Rows.First(r => r.Kind == DiffRowKind.Added).NewNumber;
        await ClickGutterAsync(session, editor, line, RawInputModifiers.Shift);

        Assert.Equal([new LineCommentRequest(LineSide.Right, 67, null), new LineCommentRequest(LineSide.Right, line, null)], requests);
    }

    private static async Task ClickGutterAsync(AppSession session, DiffEditor editor, int newLine, RawInputModifiers modifiers)
    {
        int documentLine = editor.Diff!.DocumentLineForNewLine(newLine)!.Value;
        await editor.RevealDocumentLineAsync(documentLine, null);
        await Fixture.PumpAsync(5);
        editor.TextView.EnsureVisualLines();
        VisualLine visual = editor.TextView.GetVisualLine(documentLine)!;
        DiffGutterMargin gutter = editor.GetVisualDescendants().OfType<DiffGutterMargin>().Single();
        Point at = gutter.TranslatePoint(new Point(9, visual.VisualTop - editor.TextView.VerticalOffset + 4), session.Window)!.Value;
        session.Window.MouseMove(at, modifiers);
        session.Window.MouseDown(at, MouseButton.Left, modifiers);
        session.Window.MouseUp(at, MouseButton.Left, modifiers);
        await Fixture.PumpAsync(10);
    }

    [AvaloniaFact]
    public async Task RangesSuggestionsAndTheBaseSide()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        await OpenFileAsync(session, ProgramPath);

        // A range, made from the end: the draft spans 66–69 either way round.
        CommentDraftViewModel range = pr.StartLineComment(LineSide.Right, 69, 66)!;
        Assert.Equal((66, 69), (range.StartLine!.Value, range.Line));
        Assert.Equal("Lines 66–69", range.RangeLabel);
        PullRequestViewModel.SuggestChange(range);
        Assert.StartsWith("```suggestion\nbuilder.Services.AddScoped(sp => new DashboardService(", range.Body, StringComparison.Ordinal);
        Assert.EndsWith("\n```", range.Body, StringComparison.Ordinal);

        // A line outside the diff is refused, as GitHub would.
        Assert.Null(pr.StartLineComment(LineSide.Right, 5));
        Assert.Contains("isn't part of the diff", session.Toasts.Last, StringComparison.Ordinal);

        // A deleted line comments on the base side and can't suggest.
        await OpenFileAsync(session, ImporterPath);
        CommentDraftViewModel removed = pr.StartLineComment(LineSide.Left, 32)!;
        Assert.Equal(LineSide.Left, removed.Side);
        Assert.False(removed.CanSuggest);
        Assert.Equal("Line 32 (before the change)", removed.RangeLabel);
        removed.Body = "Why remove this?";

        // Post now (no pending review yet): posted on its own, on the LEFT side.
        await pr.PostDraftNowAsync(removed);
        PostReviewCommentRequest posted = Assert.Single(session.Source.PostedComments);
        Assert.Equal((Contracts.DiffSide.Left, 32), (posted.Side, posted.Line));
        Assert.Equal("Comment posted to GitHub", session.Toasts.Last);
    }

    [AvaloniaFact]
    public async Task PostNowWithAPendingReviewJoinsItAndSaysSo()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        await OpenFileAsync(session, ProgramPath);

        CommentDraftViewModel first = pr.StartLineComment(LineSide.Right, 66)!;
        first.Body = "First";
        await pr.AddDraftToReviewAsync(first);
        CommentDraftViewModel second = pr.StartLineComment(LineSide.Right, 67)!;
        second.Body = "Second";
        await pr.PostDraftNowAsync(second);

        Assert.Empty(session.Source.PostedComments);
        Assert.Equal(2, pr.PendingComments.Count);
        Assert.Contains("pending review", session.Toasts.Last, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task ThreadsShowInlineWithCountsAndNWalksTheOpenOnes()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;

        Assert.Equal(3, pr.Threads.Count);
        Assert.Equal("2 open threads", pr.ThreadsLabel);
        Assert.Equal(1, pr.Files.Single(f => f.Path == ProgramPath).ThreadCount);
        Assert.Equal(1, pr.Files.Single(f => f.Path == ImporterPath).ThreadCount);
        Assert.Equal(0, pr.Files.Single(f => f.Path == Fixture.TopPointPath).ThreadCount);

        // The resolved thread starts collapsed under its line.
        ThreadViewModel resolved = pr.Threads.Single(t => t.IsResolved);
        Assert.True(resolved.IsCollapsed);
        Assert.NotNull(session.Find<DiffEditor>("Editor").Diff!.CardLine(resolved.CardId));

        await session.PressAsync(PhysicalKey.N);
        Assert.Equal(ProgramPath, pr.SelectedFile!.Path);
        Assert.Equal("PRRT_1", pr.CurrentThread!.Id);
        await Fixture.PumpAsync(10);
        ThreadCardView card = session.Window.GetVisualDescendants().OfType<ThreadCardView>().Single(c => ((ThreadCardContext)c.DataContext!).Thread.Id == "PRRT_1");
        Assert.True(card.IsEffectivelyVisible);
        session.Capture("26-thread.png");

        // The outdated thread leads its file.
        await session.PressAsync(PhysicalKey.N);
        Assert.Equal(ImporterPath, pr.SelectedFile!.Path);
        ThreadViewModel outdated = pr.CurrentThread!;
        Assert.True(outdated.IsOutdated);
        Assert.Equal(1, session.Find<DiffEditor>("Editor").Diff!.CardLine(outdated.CardId));

        await session.PressAsync(PhysicalKey.N, RawInputModifiers.Shift);
        Assert.Equal("PRRT_1", pr.CurrentThread!.Id);
    }

    [AvaloniaFact]
    public async Task RepliesAndResolvingGoThroughGitHub()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        ThreadViewModel thread = pr.Threads.Single(t => t.Id == "PRRT_1");
        await pr.GoToThreadAsync(thread);
        await Fixture.PumpAsync(10);

        PullRequestViewModel.StartReply(thread);
        await Fixture.PumpAsync();
        TextBox box = session.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "ReplyBox" && t.IsEffectivelyVisible);
        box.Focus();
        session.Window.KeyTextInput("Agreed.");
        await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Control);
        await Fixture.WaitUntilAsync(() => thread.Comments.Count == 3);
        Assert.Equal("Agreed.", thread.Comments[2].Body);
        Assert.False(thread.IsReplying);
        Assert.Equal("Reply posted to GitHub", session.Toasts.Last);

        await pr.ResolveAsync(thread);
        Assert.True(thread.IsResolved);
        Assert.True(thread.IsCollapsed);
        Assert.Equal("1 open thread", pr.ThreadsLabel);
        Assert.Equal(0, pr.Files.Single(f => f.Path == ProgramPath).ThreadCount);

        await pr.UnresolveAsync(thread);
        Assert.False(thread.IsResolved);
    }

    [AvaloniaFact]
    public async Task TheConversationLinksThreadsIntoTheFilesTab()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowTab(PullRequestTab.Conversation);
        await Fixture.PumpAsync(5);

        Button link = session.Find<ItemsControl>("ThreadLinks").GetVisualDescendants().OfType<Button>().First();
        Assert.NotNull(link.Command);
        link.BringIntoView();
        await Fixture.PumpAsync(5);
        await session.ClickAsync(link);
        await Fixture.PumpAsync(5);

        Assert.Equal(PullRequestTab.Files, pr.Tab);
        Assert.Equal(pr.Threads[0].Path, pr.SelectedFile!.Path);
    }

    [AvaloniaFact]
    public async Task TheTrayEditsDeletesAndSubmitsAnApproval()
    {
        await using AppSession session = await AppSession.OpenAsync(viewer: "riley-review");
        PullRequestViewModel pr = session.PullRequest;
        Assert.True(pr.CanApprove);
        await OpenFileAsync(session, ProgramPath);
        foreach ((int line, string body) in new[] { (66, "One"), (67, "Two") })
        {
            CommentDraftViewModel draft = pr.StartLineComment(LineSide.Right, line)!;
            draft.Body = body;
            await pr.AddDraftToReviewAsync(draft);
        }

        await session.PressAsync(PhysicalKey.R);
        Assert.True(pr.IsTrayOpen);
        Assert.Equal(2, pr.PendingComments.Count);

        PendingCommentViewModel first = pr.PendingComments[0];
        PullRequestViewModel.EditPending(first);
        first.EditBody = "One, edited";
        await pr.SavePendingAsync(first);
        Assert.Equal("One, edited", session.Source.Pending.Comments[0].Body);
        await pr.DeletePendingAsync(pr.PendingComments[1]);
        Assert.Single(pr.PendingComments);
        await Fixture.PumpAsync(10);
        session.Capture("27-review-tray.png");

        await pr.JumpToPendingAsync(pr.PendingComments[0]);
        Assert.Equal(ProgramPath, pr.SelectedFile!.Path);

        // Submitting goes through the dialog: the verdict is chosen there, then Submit.
        pr.ReviewSummary = "Looks good once the CORS origin is set.";
        await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Control);
        Assert.True(pr.IsSubmitOpen);
        Assert.Equal(ReviewEvent.Comment, pr.SubmitVerdict);
        await Fixture.PumpAsync(10);
        await session.ClickAsync(session.Find<RadioButton>("Approve"));
        Assert.Equal(ReviewEvent.Approve, pr.SubmitVerdict);
        Assert.Equal("Approving", pr.VerdictHeading);
        Assert.Empty(session.Source.SubmittedReviews);
        await session.ClickAsync(session.Find<Button>("SubmitReview"));
        await Fixture.WaitUntilAsync(() => session.Source.SubmittedReviews.Count == 1);

        SubmitReviewRequest submitted = session.Source.SubmittedReviews.Single();
        Assert.Equal((ReviewEvent.Approve, "Looks good once the CORS origin is set."), (submitted.Event, submitted.Body));
        await Fixture.WaitUntilAsync(() => !pr.HasPendingReview);
        Assert.Empty(pr.PendingComments);
        Assert.False(pr.IsTrayOpen);
        Assert.False(pr.IsSubmitOpen);
        Assert.Equal("Approved on GitHub", session.Toasts.Last);

        // The approval is the new "since last review" baseline: nothing newer to show.
        await Fixture.WaitUntilAsync(() => pr.Details!.LastReviewedSha == "63363e3a18632703ac564121ec781e623109464b");
        Assert.False(pr.CanShowSinceLastReview);
    }

    [AvaloniaFact]
    public async Task OnYourOwnPullRequestOnlyCommentReviewsAreOffered()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        Assert.True(pr.ViewerIsAuthor);
        Assert.False(pr.CanApprove);

        pr.OpenSubmit(ReviewEvent.Approve);
        await Fixture.PumpAsync(5);
        Assert.Equal(ReviewEvent.Comment, pr.SubmitVerdict);
        Assert.False(session.Find<RadioButton>("Approve").IsEffectivelyEnabled);
        Assert.False(session.Find<RadioButton>("RequestChanges").IsEffectivelyEnabled);
        pr.IsVerdictApprove = true;
        Assert.Equal(ReviewEvent.Comment, pr.SubmitVerdict);
        pr.CloseSubmit();

        await pr.SubmitCommentAsync();
        Assert.Equal("Write a summary or add a comment first.", pr.SubmitError);

        pr.ReviewSummary = "Self-review notes.";
        await pr.SubmitCommentAsync();
        Assert.Equal(ReviewEvent.Comment, session.Source.SubmittedReviews.Single().Event);
    }
}
