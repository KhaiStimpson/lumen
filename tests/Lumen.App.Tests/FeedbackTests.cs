using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>
/// Feedback: the queue of review comments on contoso/ledger-sync#412 (lee-m's own pull request: priya-n requested
/// changes, dmitri-k approved, a lint bot commented, one reply queued) and #418 (dmitri-k's, reviewed by priya-n and
/// alex-r, with lee-m's review requested).
/// </summary>
public sealed class FeedbackTests
{
    private const string Author = "lee-m";

    private static string Directory(int number) => Path.Combine(AppContext.BaseDirectory, "fixtures", $"contoso-ledger-{number}");

    private static PullRequestRef Ref(int number) => new() { Owner = "contoso", Name = "ledger-sync", Number = number };

    private static FixtureReviewSource Source(int number, string? viewer = null) => new(Directory(number), viewerLogin: viewer);

    /// <summary>Opens a fixture and waits for the threads and what git says changed since them.</summary>
    private static async Task<PullRequestViewModel> OpenAsync(IReviewSource source, int number)
    {
        PullRequestViewModel pr = new(source, Ref(number));
        pr.Start();
        await Fixture.WaitUntilAsync(() => !pr.IsAnalysing && pr.HasDetails && pr.Feedback.FeedbackItems.Count > 0 && pr.Feedback.FeedbackItems.Any(i => i.Change is not null));
        Assert.Null(pr.Error);
        return pr;
    }

    private static ReviewThread Thread(params (string Author, bool Pending)[] comments)
    {
        ReviewThread thread = new() { Id = "T", Path = "a.cs", Line = 3 };
        thread.Comments.AddRange(comments.Select((c, i) => new ThreadComment { Id = $"C{i}", Author = c.Author, Body = "text", IsPending = c.Pending }));
        return thread;
    }

    [Fact]
    public void AThreadWaitsOnTheAuthorWhileAReviewerHasTheLastWord()
    {
        Assert.Equal(FeedbackState.WaitingOnAuthor, FeedbackRules.StateOf(Thread(("priya-n", false)), Author));
        Assert.Equal(FeedbackState.WaitingOnAuthor, FeedbackRules.StateOf(Thread(("priya-n", false), (Author, false), ("priya-n", false)), Author));
    }

    [Fact]
    public void TheAuthorHavingTheLastWordOrAQueuedReplyWaitsOnTheReviewer()
    {
        Assert.Equal(FeedbackState.WaitingOnReviewer, FeedbackRules.StateOf(Thread(("priya-n", false), ("LEE-M", false)), Author));
        Assert.Equal(FeedbackState.WaitingOnReviewer, FeedbackRules.StateOf(Thread(("priya-n", false), (Author, true)), Author));
    }

    [Fact]
    public void SomeoneElsesPendingReplyChangesNothingAndResolvedIsResolved()
    {
        Assert.Equal(FeedbackState.WaitingOnAuthor, FeedbackRules.StateOf(Thread(("priya-n", false), ("alex-r", true)), Author));
        ReviewThread resolved = Thread(("priya-n", false));
        resolved.IsResolved = true;
        Assert.Equal(FeedbackState.Resolved, FeedbackRules.StateOf(resolved, Author));
        Assert.True(FeedbackRules.IsDraftOnly(Thread(("alex-r", true))));
        Assert.False(FeedbackRules.IsDraftOnly(Thread(("priya-n", false), ("alex-r", true))));
    }

    [Fact]
    public void LabelsComeFromTheBoldPrefixAndBotsAreBots()
    {
        Assert.Equal("Must fix", FeedbackRules.LabelOf("**Must fix:** Retrying a POST…", "priya-n"));
        Assert.Equal("Question", FeedbackRules.LabelOf("**question:** why 5?", "priya-n"));
        Assert.Equal("Nit", FeedbackRules.LabelOf("**Nit:** record struct", "dmitri-k"));
        Assert.Equal("", FeedbackRules.LabelOf("Nice, 5xx and network only.", "dmitri-k"));
        Assert.Equal("Bot", FeedbackRules.LabelOf("**Must fix:** CA2016", "contoso-lint[bot]"));
        Assert.True(FeedbackRules.IsBot("contoso-lint[bot]"));
        Assert.False(FeedbackRules.IsBot("botany"));
    }

    [Fact]
    public void FilterTokensNarrowByReviewerLabelAndFileAndWordsSearchEverything()
    {
        ReviewThread thread = new() { Id = "T", Path = "src/Ledger.Sync/Export/InvoiceExporter.cs" };
        thread.Comments.Add(new ThreadComment { Author = "priya-n", Body = "**Must fix:** Send an idempotency key." });
        thread.Comments.Add(new ThreadComment { Author = Author, Body = "Fixed in 7c1e9a2." });

        Assert.True(FeedbackFilter.Parse("").IsEmpty);
        Assert.True(FeedbackFilter.Parse("reviewer:priya label:must file:Export").Matches(thread));
        Assert.True(FeedbackFilter.Parse("label:must-fix idempotency").Matches(thread));
        Assert.True(FeedbackFilter.Parse("7c1e9a2").Matches(thread), "words match replies too");
        Assert.True(FeedbackFilter.Parse("lee-m").Matches(thread), "words match anyone in the thread");
        Assert.False(FeedbackFilter.Parse("reviewer:lee").Matches(thread), "the reviewer is whoever started the thread");
        Assert.False(FeedbackFilter.Parse("label:nit").Matches(thread));
        Assert.False(FeedbackFilter.Parse("file:RetryPolicy").Matches(thread));
        Assert.False(FeedbackFilter.Parse("idempotency cancellation").Matches(thread), "every word must match");

        FeedbackFilter parsed = FeedbackFilter.Parse("reviewer:@priya-n label:Question file:Retry words here");
        Assert.Equal("priya-n", string.Join("|", parsed.Reviewers));
        Assert.Equal("question", string.Join("|", parsed.Labels));
        Assert.Equal("Retry", string.Join("|", parsed.Files));
        Assert.Equal("words|here", string.Join("|", parsed.Words));
    }

    [Fact]
    public void WhereAPullRequestOpensFollowsTheTableAndAChoiceByHandWins()
    {
        static OpenContext Context(bool author = false, bool requested = false, string? mine = null, bool others = false, ReviewMode? remembered = null, bool local = false) =>
            new(local, author, requested, mine, "head", others, remembered);

        Assert.Equal((ReviewMode.Feedback, false), FeedbackRules.InitialMode(Context(author: true)));
        Assert.Equal((ReviewMode.Review, false), FeedbackRules.InitialMode(Context(requested: true, others: true)));
        Assert.Equal((ReviewMode.Feedback, true), FeedbackRules.InitialMode(Context(mine: "old", others: true)));
        Assert.Equal((ReviewMode.Feedback, false), FeedbackRules.InitialMode(Context(mine: "head", others: true)));
        Assert.Equal((ReviewMode.Feedback, false), FeedbackRules.InitialMode(Context(others: true)));
        Assert.Equal((ReviewMode.Review, false), FeedbackRules.InitialMode(Context()));
        Assert.Equal((ReviewMode.Review, false), FeedbackRules.InitialMode(Context(author: true, remembered: ReviewMode.Review)));
        Assert.Equal((ReviewMode.Feedback, false), FeedbackRules.InitialMode(Context(remembered: ReviewMode.Feedback)));
        Assert.Equal((ReviewMode.Review, false), FeedbackRules.InitialMode(Context(author: true, local: true)));
    }

    [AvaloniaFact]
    public async Task TheAuthorLandsOnFeedbackAndASwitchByHandIsRememberedForThatPullRequest()
    {
        string settingsPath = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");
        AppSettings settings = new();
        MainWindowViewModel shell = new(Source(412), settings, settingsPath);
        await shell.OpenAsync("contoso/ledger-sync#412");
        PullRequestViewModel pr = shell.PullRequest!;
        await Fixture.WaitUntilAsync(() => pr.HasDetails && pr.Feedback.IsFeedbackMode);
        Assert.True(pr.Feedback.FeedbackSeen);
        Assert.Contains("contoso/ledger-sync#412", settings.FeedbackSeen);
        Assert.False(settings.PullRequestModes.ContainsKey("contoso/ledger-sync#412"), "landing there by the rules isn't a choice");

        // Back to Review by hand: remembered, so the next open lands there.
        await pr.Feedback.ShowReviewModeCommand.ExecuteAsync(null);
        Assert.Equal("Review", settings.PullRequestModes["contoso/ledger-sync#412"]);
        await shell.OpenAsync("contoso/ledger-sync#412");
        PullRequestViewModel again = shell.PullRequest!;
        await Fixture.WaitUntilAsync(() => again.HasDetails);
        await Fixture.PumpAsync(10);
        Assert.True(again.Feedback.IsReviewMode);
        Assert.Equal(ReviewMode.Review, again.Feedback.RememberedMode);
        await again.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ARequestedReviewerLandsOnReviewEvenWhenOthersReviewed()
    {
        MainWindowViewModel shell = new(Source(418), new AppSettings(), Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json"));
        await shell.OpenAsync("contoso/ledger-sync#418");
        PullRequestViewModel pr = shell.PullRequest!;
        await Fixture.WaitUntilAsync(() => pr.HasDetails);
        await Fixture.PumpAsync(10);
        Assert.True(pr.Feedback.IsReviewMode);
        Assert.True(pr.Feedback.ShowAlreadyReviewed);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task OnTheirOwnPullRequestTheAuthorSeesNeedsYouWaitingOnReviewerAndResolved()
    {
        PullRequestViewModel pr = await OpenAsync(Source(412), 412);
        pr.Feedback.OpenFeedback(null);

        Assert.Equal("Needs you|Waiting on reviewer|Resolved", string.Join("|", pr.Feedback.FeedbackGroups.Select(g => g.Title)));
        IReadOnlyList<FeedbackItemViewModel> needs = pr.Feedback.FeedbackGroups[0].Items;
        Assert.Equal(4, pr.Feedback.FeedbackCount);
        Assert.True(pr.Feedback.FeedbackCountNeedsYou);

        // Must fix first; the outdated question keeps its state with the tag.
        Assert.Equal("Must fix", needs[0].LabelText);
        Assert.Contains(needs, i => i.IsOutdated && i.State == FeedbackState.WaitingOnAuthor);
        FeedbackItemViewModel addressed = needs.Single(i => i.Model.Id == "PRRT_1");
        Assert.True(addressed.LooksAddressed);
        Assert.Equal("Looks addressed · line changed in 7c1e9a2", addressed.ChangeLabel);
        Assert.Equal("not replied", addressed.NoteLabel);
        Assert.Contains("suggested change", needs.Single(i => i.Model.Id == "PRRT_3").NoteLabel, StringComparison.Ordinal);

        // The queued reply (RetryPolicy:17) and the posted answer wait on the reviewer; resolved threads are collapsed.
        IReadOnlyList<FeedbackItemViewModel> waiting = pr.Feedback.FeedbackGroups[1].Items;
        Assert.Contains(waiting, i => i.Model.Id == "PRRT_2" && i.IsReplyQueued);
        Assert.Contains(waiting, i => i.Model.Id == "PRRT_5" && i.Excerpt.StartsWith("You: ", StringComparison.Ordinal));
        Assert.True(pr.Feedback.FeedbackGroups[2].IsCollapsed);

        // The thread card in the diff says the same, in words.
        ThreadViewModel card = pr.Threads.Single(t => t.Id == "PRRT_1");
        Assert.Equal(("Needs you", "looks addressed"), (card.FeedbackStateText, card.FeedbackHint));
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task OnSomeoneElsesPullRequestTheGroupsAreNamedFromTheAuthorsSideAndDraftsAreLeftOut()
    {
        FixtureReviewSource source = Source(418, viewer: "lee-m");
        PullRequestViewModel pr = await OpenAsync(source, 418);

        // lee-m starts a review: a draft thread only they can see isn't anyone's feedback yet.
        await source.AddPendingCommentAsync(new AddPendingCommentRequest { PullRequest = Ref(418), Path = "src/Ledger.Sync/Export/BatchOptions.cs", Line = 5, Body = "Draft" }, default);
        await Fixture.WaitUntilAsync(() => pr.Threads.Any(t => t.IsPendingOnly));
        pr.Feedback.OpenFeedback(null);

        Assert.Equal("Waiting on the author|Waiting on reviewer|Resolved", string.Join("|", pr.Feedback.FeedbackGroups.Select(g => g.Title)));
        Assert.DoesNotContain(pr.Feedback.FeedbackItems, i => i.Thread.IsPendingOnly);
        Assert.Equal(3, pr.Feedback.FeedbackCount);
        Assert.False(pr.Feedback.FeedbackCountNeedsYou);
        Assert.Equal("dmitri-k hasn't replied", pr.Feedback.FeedbackItems.Single(i => i.Model.Id == "PRRT_21").NoteLabel);
        Assert.Equal("Waiting on the author", pr.Threads.Single(t => t.Id == "PRRT_21").FeedbackStateText);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ByReviewerReadsEachReviewWholeAndBotsSitCollapsedWhenSettled()
    {
        PullRequestViewModel pr = await OpenAsync(Source(412), 412);
        pr.Feedback.OpenFeedback(null);
        pr.Feedback.FeedbackGrouping = FeedbackGrouping.Reviewer;

        Assert.Equal("priya-n|dmitri-k|contoso-lint[bot]", string.Join("|", pr.Feedback.FeedbackGroups.Select(g => g.Title)));
        FeedbackGroupViewModel priya = pr.Feedback.FeedbackGroups[0];
        Assert.True(priya.IsChangesRequested);
        Assert.StartsWith("The retry wrapper is the right shape", priya.Body, StringComparison.Ordinal);
        Assert.Contains("reviewed 3f2a1c0 · 3 commits behind head", priya.Meta, StringComparison.Ordinal);
        Assert.Equal("3 of 6 settled", priya.SettledLabel);
        Assert.Equal("1|2|3|4|5", string.Join("|", priya.Items.Select(i => i.Number)));
        Assert.Single(priya.ResolvedItems);
        Assert.True(pr.Feedback.FeedbackGroups[2].IsCollapsed);
        Assert.False(priya.IsCollapsed);

        pr.Feedback.FeedbackGrouping = FeedbackGrouping.File;
        Assert.All(pr.Feedback.FeedbackGroups, g => Assert.All(g.Items, i => Assert.Equal(g.Title, i.Path)));
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task QueueReplyAndResolveThenPostingSendsTheResolvesAndTheReRequestWithTheReview()
    {
        FixtureReviewSource source = Source(412);
        PullRequestViewModel pr = await OpenAsync(source, 412);
        pr.Feedback.OpenFeedback(pr.Threads.Single(t => t.Id == "PRRT_1"));
        Assert.Equal("PRRT_1", pr.Feedback.SelectedFeedback!.Id);

        // A changed line starts the reply with where it was fixed; the author finishes it.
        Assert.Equal("Fixed in 7c1e9a2. ", pr.Feedback.SelectedFeedback.Thread.ReplyDraft);
        pr.Feedback.SelectedFeedback.Thread.ReplyDraft += "Each post now carries an idempotency key.";
        await pr.Feedback.QueueReplyAndResolveCommand.ExecuteAsync(null);

        PendingComment queued = source.Pending.Comments.Single(c => c.ThreadId == "PRRT_1");
        Assert.True(queued.IsReply);
        Assert.Equal("Fixed in 7c1e9a2. Each post now carries an idempotency key.", queued.Body);
        Assert.Empty(source.SubmittedReviews);
        await Fixture.WaitUntilAsync(() => pr.Feedback.FeedbackItems.Single(i => i.Id == "PRRT_1").State == FeedbackState.WaitingOnReviewer);
        Assert.True(pr.Feedback.FeedbackItems.Single(i => i.Id == "PRRT_1").IsResolveQueued);
        Assert.Equal(2, pr.Feedback.QueuedReplyCount);

        // Since review, compared from priya-n's review: post both replies and ask her again.
        pr.Feedback.ShowSinceReview("priya-n");
        await pr.Feedback.LoadSinceAsync();
        Assert.Equal("Post 2 replies and re-request priya-n", pr.Feedback.SinceRerequestLabel);
        Assert.Contains(pr.Feedback.SinceChecklist, c => c.Item.Id == "PRRT_1" && c.IsOk && c.Detail == "changed, reply queued");
        Assert.Contains(pr.Feedback.SinceChecklist, c => c.Item.Id == "PRRT_3" && c.IsCrit);
        Assert.Equal("1 Must fix is still open. You can still post, but priya-n will probably come back to it.", pr.Feedback.SinceMustFixWarning);
        await pr.Feedback.PostRepliesAndRerequestCommand.ExecuteAsync(null);

        SubmitReviewRequest submitted = Assert.Single(source.SubmittedReviews);
        Assert.Equal(ReviewEvent.Comment, submitted.Event);
        Assert.Equal("PRRT_1", string.Join("|", submitted.ResolveThreadIds));
        Assert.Equal("priya-n", string.Join("|", submitted.RequestReviewers));
        Assert.True(source.Threads.Single(t => t.Id == "PRRT_1").IsResolved);
        Assert.False(source.Threads.Single(t => t.Id == "PRRT_2").IsResolved, "queued without resolve");
        Assert.Equal("2 replies posted; asked priya-n to review again", pr.Toast);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ReRequestingAsksOnlyTheReviewersThatWereTicked()
    {
        FixtureReviewSource source = Source(412);
        PullRequestViewModel pr = await OpenAsync(source, 412);
        pr.PendingComments.Clear();

        Assert.True(await pr.Feedback.PostRepliesAsync(["priya-n", "alex-r"]));

        Assert.Equal(["priya-n", "alex-r"], Assert.Single(source.ReviewerRequests).Logins);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ResolvedThreadsStayShownWhenTheListRefreshes()
    {
        PullRequestViewModel pr = await OpenAsync(Source(412), 412);
        pr.Feedback.FeedbackGrouping = FeedbackGrouping.Reviewer;
        FeedbackGroupViewModel group = pr.Feedback.FeedbackGroups.First(g => g.HasResolved);
        group.IsResolvedShown = true;

        pr.Feedback.RefreshFeedback();

        Assert.True(pr.Feedback.FeedbackGroups.Single(g => g.Key == group.Key).IsResolvedShown);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task AFailedComparisonDoesNotLeaveAnotherReviewersFilesUp()
    {
        (IReviewSource source, HeldReviewSource held) = HeldReviewSource.Around(Source(412));
        PullRequestViewModel pr = await OpenAsync(source, 412);
        pr.Feedback.ShowSinceReview("priya-n");
        await pr.Feedback.LoadSinceAsync();
        Assert.True(pr.Feedback.HasSinceFiles);
        held.Hold = (method, _) => method == nameof(IReviewSource.GetDiffRangeAsync)
            ? Task.FromException(new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "no network")))
            : null;

        pr.Feedback.ShowSinceReview("dmitri-k");
        await pr.Feedback.LoadSinceAsync();

        Assert.Equal("Couldn't compare: no network", pr.Feedback.SinceNote);
        Assert.Empty(pr.Feedback.SinceFiles);
        Assert.Empty(pr.Feedback.SinceUntouched);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task AFailureAfterTheReviewPostedIsShown()
    {
        FixtureReviewSource source = Source(412);
        source.FollowUpFailure = "priya-n can't be requested: she isn't a collaborator.";
        PullRequestViewModel pr = await OpenAsync(source, 412);
        Assert.True(await pr.Feedback.PostRepliesAsync(["priya-n"]));
        Assert.Equal("The review posted, but then: priya-n can't be requested: she isn't a collaborator.", pr.Feedback.FollowUpError);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task SomeoneElsesReplyPostsAtOnceUnlessTheyHaveAReviewInProgress()
    {
        FixtureReviewSource source = Source(418, viewer: "lee-m");
        PullRequestViewModel pr = await OpenAsync(source, 418);
        Assert.False(pr.HasPendingReview);
        pr.Feedback.OpenFeedback(pr.Threads.Single(t => t.Id == "PRRT_22"));
        Assert.Equal("Reply", pr.Feedback.FeedbackPrimaryLabel);
        Assert.Equal("", pr.Feedback.SelectedFeedback!.Thread.ReplyDraft);

        pr.Feedback.SelectedFeedback.Thread.ReplyDraft = "The docs page was updated last month: 250 is right.";
        await pr.Feedback.SendFeedbackReplyAsync();
        ThreadComment posted = source.Threads.Single(t => t.Id == "PRRT_22").Comments.Last();
        Assert.Equal(("lee-m", false), (posted.Author, posted.IsPending));
        Assert.Empty(source.Pending.Comments);

        // With a review started, the next reply goes into it.
        await source.AddPendingCommentAsync(new AddPendingCommentRequest { PullRequest = Ref(418), Path = "src/Ledger.Sync/Export/BatchOptions.cs", Line = 5, Body = "Draft" }, default);
        await Fixture.WaitUntilAsync(() => pr.HasPendingReview);
        pr.Feedback.OpenFeedback(pr.Threads.Single(t => t.Id == "PRRT_23"));
        pr.Feedback.SelectedFeedback!.Thread.ReplyDraft = "Agreed on Flush.";
        await pr.Feedback.SendFeedbackReplyAsync();
        Assert.Contains(source.Pending.Comments, c => c.ThreadId == "PRRT_23" && c.IsReply && c.Body == "Agreed on Flush.");
        Assert.Empty(source.SubmittedReviews);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task ShiftFGoesToTheThreadAtTheCaretAndComesBackToTheSameFileAndPlace()
    {
        PullRequestViewModel pr = await OpenAsync(Source(412), 412);
        FileEntryViewModel retry = pr.Files.Single(f => f.Name == "RetryPolicy.cs");
        await pr.SelectFileAsync(retry);
        NavigationPlace place = new(retry.Path, false, LineSide.Right, 17, 4, 120, false, 9);
        pr.CurrentPlaceProvider = () => pr.ShownPath == retry.Path ? place : null;
        NavigationPlace? restored = null;
        pr.PlaceRestoreRequested += (_, p) => restored = p;

        await pr.Feedback.ToggleFeedbackAsync();
        Assert.True(pr.Feedback.IsFeedbackMode);
        Assert.Equal("PRRT_2", pr.Feedback.SelectedFeedback!.Id);

        // While in Feedback something else gets shown; Shift+F still returns to where Review was left.
        pr.Feedback.MoveFeedback(+1);
        await pr.SelectFileAsync(pr.Files.Single(f => f.Name == "ExportLog.cs"));
        await pr.Feedback.ToggleFeedbackAsync();
        Assert.True(pr.Feedback.IsReviewMode);
        Assert.Equal(retry.Path, pr.SelectedFile!.Path);
        Assert.Equal(place, restored);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task FeedbackKeysWorkInTheWindowAndLeaveReviewsKeysAlone()
    {
        await using AppSession session = await AppSession.OpenAsync(fixtureDirectory: Directory(412));
        PullRequestViewModel pr = session.PullRequest;
        await Fixture.WaitUntilAsync(() => pr.Feedback.FeedbackItems.Any(i => i.Change is not null));
        Assert.True(pr.Feedback.IsReviewMode);
        string? shown = pr.SelectedFile?.Path;

        await session.PressAsync(PhysicalKey.F, RawInputModifiers.Shift);
        Assert.True(pr.Feedback.IsFeedbackMode);
        Assert.True(session.Find<Views.FeedbackView>("Feedback").IsEffectivelyVisible);
        FeedbackItemViewModel? first = pr.Feedback.SelectedFeedback;
        Assert.Equal(FeedbackState.WaitingOnAuthor, first!.State);

        // J / K move through the queue, not the slices; R goes to the reply box; Esc leaves it.
        await session.PressAsync(PhysicalKey.J);
        Assert.NotEqual(first, pr.Feedback.SelectedFeedback);
        await session.PressAsync(PhysicalKey.K);
        Assert.Equal(first.Id, pr.Feedback.SelectedFeedback!.Id);
        Assert.True(pr.Feedback.IsFeedbackMode);
        await session.PressAsync(PhysicalKey.R);
        await Fixture.PumpAsync(5);
        Assert.Equal("FeedbackReply", (session.Window.FocusManager?.GetFocusedElement() as TextBox)?.Name);
        await session.PressAsync(PhysicalKey.Escape);
        Assert.Null(session.Window.FocusManager?.GetFocusedElement() as TextBox);
        Assert.False(pr.IsTrayOpen, "R replies in Feedback; it doesn't open the Review tab");

        // Enter opens the comment's line in Review; Shift+F from there comes back.
        await session.PressAsync(PhysicalKey.Enter);
        Assert.True(pr.Feedback.IsReviewMode);
        Assert.Equal(first.Path, pr.SelectedFile!.Path);
        await session.PressAsync(PhysicalKey.F, RawInputModifiers.Shift);
        Assert.True(pr.Feedback.IsFeedbackMode);
        await session.PressAsync(PhysicalKey.F, RawInputModifiers.Shift);
        Assert.True(pr.Feedback.IsReviewMode);
        Assert.Equal(first.Path, pr.SelectedFile!.Path);
        Assert.NotNull(shown);
    }

    [AvaloniaFact]
    public async Task TheAlreadyReviewedCardShowsForAnotherReviewerUntilTheyOpenFeedback()
    {
        PullRequestViewModel pr = await OpenAsync(Source(418, viewer: "lee-m"), 418);
        Assert.True(pr.Feedback.ShowAlreadyReviewed);
        Assert.Equal("Already reviewed by 2 people", pr.Feedback.AlreadyReviewedTitle);
        Assert.Equal("priya-n|alex-r", string.Join("|", pr.Feedback.AlreadyReviewers.Select(r => r.Login)));
        Assert.Equal("3 comments waiting on dmitri-k, 1 of them looks addressed. Reading them first avoids saying the same thing twice.", pr.Feedback.AlreadyReviewedText);
        Assert.Equal("Review", pr.Feedback.ReviewTabTitle);

        pr.Feedback.ShowFeedbackMode();
        Assert.False(pr.Feedback.ShowAlreadyReviewed);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TheAlreadyReviewedCardNeverShowsOnYourOwnPullRequestWhoseReviewTabIsReplies()
    {
        PullRequestViewModel pr = await OpenAsync(Source(412), 412);
        Assert.False(pr.Feedback.ShowAlreadyReviewed);
        Assert.Equal("Replies", pr.Feedback.ReviewTabTitle);
        Assert.Single(pr.Feedback.QueuedReplies);
        Assert.Equal("priya-n", string.Join("|", pr.Feedback.RerequestChoices.Where(c => c.IsChecked).Select(c => c.Login)));
        Assert.Equal("Post 1 reply and re-request priya-n", pr.Feedback.PostRepliesLabel);
        await pr.DisposeAsync();
    }

    [AvaloniaFact]
    public async Task TheAlreadyReviewedCardStaysAwayOnceFeedbackWasSeenOrWhenNobodyReviewed()
    {
        // Feedback was opened on this pull request before (the window remembers it).
        PullRequestViewModel seen = new(Source(418, viewer: "lee-m"), Ref(418)) { Feedback = { FeedbackSeen = true } };
        seen.Start();
        await Fixture.WaitUntilAsync(() => seen.HasDetails && seen.Feedback.FeedbackItems.Count > 0);
        Assert.False(seen.Feedback.ShowAlreadyReviewed);
        await seen.DisposeAsync();

        // A pull request nobody has reviewed.
        PullRequestViewModel quiet = new(new FixtureReviewSource(Path.Combine(AppContext.BaseDirectory, "fixtures", "razor-pages-app-pr"), viewerLogin: "lee-m"), Fixture.PullRequest);
        quiet.Start();
        await Fixture.WaitUntilAsync(() => !quiet.IsAnalysing && quiet.HasDetails);
        Assert.False(quiet.Feedback.ShowAlreadyReviewed);
        Assert.Empty(quiet.Feedback.AlreadyReviewers);
        await quiet.DisposeAsync();
    }
}
