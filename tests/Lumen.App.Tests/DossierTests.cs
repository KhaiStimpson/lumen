using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Lumen.App.Markdown;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>
/// The right pane's Dossier and Review tab and the submit dialog: the pure reasoning on its own, then the real window
/// on real symbols (the razor-pages-app-pr fixture, whose pending review the tests post to).
/// </summary>
public sealed class DossierTests
{
    private const string OrderService = "src/Shop.Web/Services/OrderService.cs";
    private const string OrderServiceInterface = "src/Shop.Web/Services/IOrderService.cs";

    // ------------------------------------------------------------------------------------- labels

    [Theory]
    [InlineData("The signature changed to `SaveAsync(Order)`, but:", "The signature changed to SaveAsync(Order), but:")]
    [InlineData("**Must** see [the docs](https://example.com) and __this__", "Must see the docs and this")]
    [InlineData("callers:\n- `a.cs:1` in `A`\n- b", "callers:\n• a.cs:1 in A\n• b")]
    public void PreviewsReadMarkdownAsPlainText(string markdown, string plain) =>
        Assert.Equal(plain, MarkdownText.Plain(markdown));

    [Theory]
    [InlineData("**Must fix:** the callers", ReviewLabel.MustFix, "the callers")]
    [InlineData("**Question:** why?", ReviewLabel.Question, "why?")]
    [InlineData("**nit:** spacing", ReviewLabel.Nit, "spacing")]
    [InlineData("**Nit:**", ReviewLabel.Nit, "")]
    [InlineData("Plain comment", ReviewLabel.None, "Plain comment")]
    public void ALabelIsTheBoldPrefixTheCommentStartsWith(string body, ReviewLabel label, string rest)
    {
        (ReviewLabel Label, string Remainder) read = ReviewLabels.Read(body);
        Assert.Equal(label, read.Label);
        Assert.Equal(rest, read.Remainder);
    }

    [Fact]
    public void SettingALabelReplacesTheOldOneAndNoneTakesItOff()
    {
        string body = ReviewLabels.With("the callers", ReviewLabel.Question);
        Assert.Equal("**Question:** the callers", body);
        body = ReviewLabels.With(body, ReviewLabel.MustFix);
        Assert.Equal("**Must fix:** the callers", body);
        Assert.Equal("the callers", ReviewLabels.With(body, ReviewLabel.None));

        // The composer's chips toggle: the same chip again takes the label off.
        CommentDraftViewModel draft = new("draft:1", "a.cs", Diff.LineSide.Right, 3, null, null) { Body = "the callers" };
        draft.SetLabel("MustFix");
        Assert.True(draft.IsMustFix);
        draft.SetLabel("MustFix");
        Assert.Equal(ReviewLabel.None, draft.Label);
        Assert.Equal("the callers", draft.Body);
    }

    // ------------------------------------------------------------------------------------- signatures

    private static OutlineItem Item(string name, string detail, int line, int endLine, int depth, CodeSymbolKind kind = CodeSymbolKind.Method) =>
        new() { Name = name, Detail = detail, Line = line, EndLine = endLine, Depth = depth, Kind = kind };

    private static readonly OutlineItem HeadType = Item("OrderService", "OrderService", 1, 100, 0, CodeSymbolKind.Class);

    [Fact]
    public void TheSignatureIsComparedWithTheSameMemberInTheSameTypeInTheBase()
    {
        OutlineItem head = Item("SaveAsync", "SaveAsync(Order, CancellationToken, bool)", 30, 36, 1);
        IReadOnlyList<OutlineItem> headOutline = [HeadType, head];

        // Same name, other parameters: changed, and the base's detail is kept to show.
        (SignatureState State, string? BaseDetail) changed = DossierAnalysis.CompareSignature(head, headOutline, [HeadType, Item("SaveAsync", "SaveAsync(Order, CancellationToken)", 28, 34, 1)]);
        Assert.Equal((SignatureState.Changed, "SaveAsync(Order, CancellationToken)"), changed);

        // Same detail: unchanged, wherever it moved to.
        Assert.Equal(SignatureState.Unchanged, DossierAnalysis.CompareSignature(head, headOutline, [HeadType, Item("SaveAsync", head.Detail, 50, 56, 1)]).State);

        // Not in the base under this name (or only in another type): new, or renamed.
        Assert.Equal(SignatureState.New, DossierAnalysis.CompareSignature(head, headOutline, [HeadType, Item("Save", "Save(Order)", 28, 34, 1)]).State);
        OutlineItem otherType = Item("CartService", "CartService", 1, 100, 0, CodeSymbolKind.Class);
        Assert.Equal(SignatureState.New, DossierAnalysis.CompareSignature(head, headOutline, [otherType, Item("SaveAsync", "SaveAsync(Order)", 28, 34, 1)]).State);

        // Overloads with none matching can't be told apart; no base outline is unknown too.
        IReadOnlyList<OutlineItem> overloads = [HeadType, Item("SaveAsync", "SaveAsync(Order)", 20, 24, 1), Item("SaveAsync", "SaveAsync(Order, int)", 26, 30, 1)];
        Assert.Equal(SignatureState.Unknown, DossierAnalysis.CompareSignature(head, headOutline, overloads).State);
        Assert.Equal(SignatureState.Unknown, DossierAnalysis.CompareSignature(head, headOutline, null).State);
    }

    // ------------------------------------------------------------------------------------- findings

    [Fact]
    public void TheFindingIsAPlainVerdictFromTheSignatureAndWhereTheCallersStand()
    {
        // Callers not loaded yet: nothing to say.
        Assert.Null(DossierAnalysis.Assess(SignatureState.Changed, null));

        // Changed, with call sites this PR didn't touch: look at them.
        DossierFinding check = DossierAnalysis.Assess(SignatureState.Changed, [CallerState.Changed, CallerState.Unchanged, CallerState.Outside])!;
        Assert.True(check.IsCheck);
        Assert.Equal("Check", check.Label);
        Assert.Equal("2 callers weren't changed by this PR. 1 is outside it.", check.Text);

        // Changed, and every call site moved with it.
        DossierFinding ok = DossierAnalysis.Assess(SignatureState.Changed, [CallerState.Changed, CallerState.Changed])!;
        Assert.True(ok.IsOk);
        Assert.Equal("All 2 callers were changed in this PR too.", ok.Text);

        // New and uncalled is worth knowing; an unchanged signature has nothing to lead with.
        Assert.True(DossierAnalysis.Assess(SignatureState.New, [])!.IsInfo);
        Assert.Null(DossierAnalysis.Assess(SignatureState.Unchanged, [CallerState.Outside]));
        Assert.Null(DossierAnalysis.Assess(SignatureState.New, [CallerState.Outside]));
    }

    [Fact]
    public void ACallersStateComesFromWhetherThisChangeTouchedItsLineAndFile()
    {
        Assert.Equal(CallerState.Changed, DossierAnalysis.StateOf(new SymbolLocation { InChange = true, OnChangedLine = true }));
        Assert.Equal(CallerState.Unchanged, DossierAnalysis.StateOf(new SymbolLocation { InChange = true }));
        Assert.Equal(CallerState.Outside, DossierAnalysis.StateOf(new SymbolLocation()));
    }

    [Fact]
    public void TheCommentQuotesTheCallSitesThisChangeDidNotTouch()
    {
        static SymbolUsage Call(string path, int line, bool changed, string enclosing) => new()
        {
            Location = new SymbolLocation { Path = path, Line = line, InChange = changed, OnChangedLine = changed },
            Kind = UsageKind.Call,
            Enclosing = enclosing,
        };

        DossierCallerViewModel[] callers = new[]
        {
            new DossierCallerViewModel(Call("Jobs/Nightly.cs", 58, false, "NightlyJob.Run()"), "", true, _ => Task.CompletedTask),
            new DossierCallerViewModel(Call("Pages/Checkout.cshtml.cs", 75, true, "CheckoutModel.OnPostAsync()"), "slice 1", true, _ => Task.CompletedTask),
        };
        string comment = DossierAnalysis.CommentFor("SaveAsync", "SaveAsync(Order, CancellationToken, bool)", callers);
        Assert.Equal("The signature changed to `SaveAsync(Order, CancellationToken, bool)`, but this caller wasn't changed by this PR:\n- `Jobs/Nightly.cs:58` in `NightlyJob.Run()`", comment);
        Assert.Equal("Jobs/Nightly.cs:58 · outside this PR", callers[0].WhereLabel);
        Assert.True(callers[0].NeedsLook);
        Assert.False(callers[1].NeedsLook);
    }

    // ------------------------------------------------------------------------------------- the window

    /// <summary>Waits until the Dossier is on <paramref name="member"/> and its caller search has answered.</summary>
    private static async Task WaitForDossierAsync(PullRequestViewModel pr, string member)
    {
        await Fixture.WaitUntilAsync(
            () => pr.Dossier.DossierMember?.Name == member && pr.Dossier.DossierCallersStatus != "Looking for callers…" && (pr.Dossier.DossierCallers.Count > 0 || pr.Dossier.HasDossierCallersStatus),
            TimeSpan.FromSeconds(60));
        await Fixture.PumpAsync(10);
    }

    private static string Describe(PullRequestViewModel pr) =>
        $"{pr.Dossier.DossierTitle} [{pr.Dossier.DossierSignature}] {pr.Dossier.DossierCallersStatus} " + string.Join(" | ", pr.Dossier.DossierCallers.Select(c => $"{c.StateLabel} {c.WhereLabel}"));

    [AvaloniaFact]
    public async Task TheDossierFollowsTheCaretIntoAMemberAndListsItsCallersThroughTheInterface()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(OrderService, withBase: true);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);
        Assert.True(pr.IsRightPaneOpen);
        Assert.True(pr.IsDossierTab);

        // Between members the Dossier shows the slice.
        await session.CaretOnAsync("GetOrderAsync");
        await WaitForDossierAsync(pr, "GetOrderAsync");
        Assert.Equal("OrderService.GetOrderAsync", pr.Dossier.DossierTitle);

        // Renamed from GetOrder: the base has no member of this name in OrderService.
        Assert.Equal(SignatureState.New, pr.Dossier.DossierSignature);
        Assert.Equal("new here, or renamed", pr.Dossier.DossierSignatureLabel);

        // Pages call it through IOrderService (dependency injection): those count as its callers too.
        Assert.Contains(pr.Dossier.DossierCallers, c => c.Location.Path == "src/Shop.Web/Pages/Orders/Edit.cshtml.cs" && c.LineText.Contains("_orderService.GetOrderAsync", StringComparison.Ordinal));
        Assert.Contains(pr.Dossier.DossierCallers, c => c.Caller == "OnGetLinesAsync(int, CancellationToken)");
        Assert.Matches(@"^\d+ · \d+ in this PR$", pr.Dossier.DossierCallersHeading);
        Assert.Equal(pr.Dossier.DossierCallers.OrderBy(c => c.State switch { CallerState.Outside => 0, CallerState.Unchanged => 1, _ => 2 }).Select(c => c.State), pr.Dossier.DossierCallers.Select(c => c.State));
        Assert.True(session.Find<StackPanel>("DossierMember").IsEffectivelyVisible, Describe(pr));
        session.Capture("dossier-1-caller-through-interface.png");

        // A caller goes there, with history to come back.
        int back = pr.History.Back.Count;
        DossierCallerViewModel caller = pr.Dossier.DossierCallers[0];
        await caller.OpenCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(20);
        Assert.Equal(caller.Location.Path, pr.ShownPath);
        Assert.Equal(back + 1, pr.History.Back.Count);

        // P pins: the Dossier stays on GetOrderAsync wherever the caret goes, until P again.
        await session.PressAsync(PhysicalKey.Escape);
        await session.PressAsync(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await Fixture.WaitUntilAsync(() => pr.ShownPath == OrderService);
        await session.WaitForSymbolsAsync(OrderService);
        await session.CaretOnAsync("GetOrderAsync");
        await WaitForDossierAsync(pr, "GetOrderAsync");
        Assert.True(session.Window.FocusManager?.GetFocusedElement() is not TextBox);
        session.Window.Focus();
        await session.PressAsync(PhysicalKey.P);
        Assert.True(pr.Dossier.IsDossierPinned);
        await session.CaretOnAsync("ListAsync");
        await Fixture.PumpAsync(20);
        Assert.Equal("GetOrderAsync", pr.Dossier.DossierMember?.Name);
        session.Window.Focus();
        await session.PressAsync(PhysicalKey.P);
        Assert.False(pr.Dossier.IsDossierPinned);
        await session.CaretOnAsync("ListAsync");
        await WaitForDossierAsync(pr, "ListAsync");
    }

    [AvaloniaFact]
    public async Task CallersAreNumberedForPeekingAndSayWhetherYouHaveReadThem()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(OrderService, withBase: true);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);
        await session.CaretOnAsync("GetOrderAsync");
        await WaitForDossierAsync(pr, "GetOrderAsync");

        // Numbered in list order; the key strip says which digits peek.
        Assert.Equal(Enumerable.Range(1, pr.Dossier.DossierCallers.Count), pr.Dossier.DossierCallers.Select(c => c.Number));
        Assert.Equal(pr.Dossier.DossierCallers.Count == 1 ? "1" : $"1–{Math.Min(9, pr.Dossier.DossierCallers.Count)}", pr.Dossier.DossierPeekKeysLabel);

        // Read or unread only means something inside the PR; ticking the caller's file Viewed makes it read.
        Assert.All(pr.Dossier.DossierCallers.Where(c => c.State == CallerState.Outside), c => Assert.Null(c.IsRead));
        DossierCallerViewModel edit = pr.Dossier.DossierCallers.First(c => c.Location.Path == "src/Shop.Web/Pages/Orders/Edit.cshtml.cs");
        Assert.Equal("Unread", edit.ReadLabel);
        await pr.ToggleViewedAsync(pr.Files.First(f => f.Path == edit.Location.Path));
        await Fixture.PumpAsync(5);
        Assert.Equal("Read", edit.ReadLabel);

        // A digit peeks at that caller under the caret's line: the file and the Dossier stay where they were.
        int number = edit.Number;
        Assert.InRange(number, 1, 9);
        session.Window.Focus();
        await session.PressAsync(PhysicalKey.Digit0 + number);
        await Fixture.WaitUntilAsync(() => pr.IsPeekOpen);
        Assert.Equal(edit.Location.Path, pr.Peek!.Target.Path);
        Assert.Equal(edit.Location.Line, pr.Peek.Target.Line);
        Assert.Equal(OrderService, pr.ShownPath);
        Assert.Equal("GetOrderAsync", pr.Dossier.DossierMember?.Name);
        session.Capture("dossier-6-peek-caller.png");
        await session.PressAsync(PhysicalKey.Escape);
        await Fixture.WaitUntilAsync(() => !pr.IsPeekOpen);
    }

    [AvaloniaFact]
    public async Task TheSliceNumbersAndWhyTogetherLiveOnTheSliceHeader()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(OrderService, withBase: true);
        PullRequestViewModel pr = session.PullRequest;
        await Fixture.PumpAsync(20);
        Assert.True(pr.Slices.HasCurrentSlice);

        StackPanel title = session.Find<StackPanel>("SliceTitle");
        StackPanel why = Assert.IsType<StackPanel>(ToolTip.GetTip(title));
        Assert.IsType<Grid>(ToolTip.GetTip(session.Find<Border>("SliceBarArea")));

        // Hovering the title shows why the files are together, bound to the current slice.
        ToolTip.SetIsOpen(title, true);
        await Fixture.PumpAsync(10);
        Assert.Same(pr, why.DataContext);
        ItemsControl edges = why.GetLogicalDescendants().OfType<ItemsControl>().First();
        Assert.Equal(pr.Slices.CurrentSlice!.Edges.Count, edges.ItemCount);
        ToolTip.SetIsOpen(title, false);
        Assert.DoesNotContain(session.Window.GetVisualDescendants().OfType<Control>(), c => c.Name == "WhySection");
    }

    /// <summary>
    /// A copy of the fixture's head where IOrderService.SaveAsync and OrderService.SaveAsync gain a parameter on the same
    /// line (the diff the fixture records stays true line for line), so the Dossier sees a real signature change.
    /// </summary>
    private static string HeadWithChangedSaveAsync()
    {
        string copy = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"head-{Guid.NewGuid():N}");
        foreach (string file in Directory.EnumerateFiles(SymbolReviewSource.FixtureHead, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(copy, Path.GetRelativePath(SymbolReviewSource.FixtureHead, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        foreach ((string path, string from, string to) in new[]
                 {
                     (OrderServiceInterface, "Task SaveAsync(Order order, CancellationToken cancellationToken = default);", "Task SaveAsync(Order order, CancellationToken cancellationToken = default, bool notifyCustomer = false);"),
                     (OrderService, "public async Task SaveAsync(Order order, CancellationToken cancellationToken = default)", "public async Task SaveAsync(Order order, CancellationToken cancellationToken = default, bool notifyCustomer = false)"),
                 })
        {
            string file = Path.Combine(copy, path);
            string text = File.ReadAllText(file);
            Assert.Contains(from, text);
            File.WriteAllText(file, text.Replace(from, to, StringComparison.Ordinal));
        }

        return copy;
    }

    [AvaloniaFact]
    public async Task AChangedSignatureWithUntouchedCallersBecomesACommentTheReviewTabAndTheSubmitDialog()
    {
        string head = HeadWithChangedSaveAsync();
        try
        {
            await using NavigationSession session = await NavigationSession.OpenAsync(OrderServiceInterface, withBase: true, headDirectory: head);
            PullRequestViewModel pr = session.PullRequest;
            FixtureReviewSource fixture = (Services.FixtureReviewSource)session.Source.Inner;
            pr.ShowFullFile = true;
            await Fixture.PumpAsync(20);

            // The Dossier on IOrderService.SaveAsync: the signature changed, and a caller's line wasn't touched.
            await session.CaretOnAsync("SaveAsync");
            await WaitForDossierAsync(pr, "SaveAsync");
            Assert.Equal(SignatureState.Changed, pr.Dossier.DossierSignature);
            Assert.Equal("SaveAsync(Order, CancellationToken)", pr.Dossier.DossierBaseSignature);
            Assert.Equal("SaveAsync(Order, CancellationToken, bool)", pr.Dossier.DossierHeadSignature);
            Assert.Contains(pr.Dossier.DossierCallers, c => c.State != CallerState.Changed);
            Assert.True(pr.Dossier.DossierFinding?.IsCheck, Describe(pr));
            Assert.Matches(@"^\d+ callers? (wasn't|weren't) changed by this PR\.", pr.Dossier.DossierFinding!.Text);
            session.Capture("dossier-2-signature-changed.png");

            // + Comment with this evidence: a composer in the pane, quoting the untouched call sites, not under the line.
            await session.ClickAsync(session.Find<Button>("DossierFindingComment"));
            await Fixture.PumpAsync(10);
            CommentDraftViewModel composer = pr.Dossier.DossierComposer!;
            Assert.True(composer.IsInPane);
            Assert.StartsWith("The signature changed to `SaveAsync(Order, CancellationToken, bool)`", composer.Body);
            foreach (DossierCallerViewModel caller in pr.Dossier.DossierCallers.Where(c => c.State != CallerState.Changed))
            {
                Assert.Contains($"`{caller.Location.Path}:{caller.Location.Line}`", composer.Body);
            }

            Assert.Empty(session.View.GetVisualDescendants().OfType<Views.DraftCardView>());
            await Fixture.PumpAsync(20);
            Assert.True(session.Find<TextBox>("DossierComposer").IsFocused, $"Focused: {session.Window.FocusManager?.GetFocusedElement()?.GetType().Name} {(session.Window.FocusManager?.GetFocusedElement() as Control)?.Name}");
            await session.ClickAsync(session.Find<ToggleButton>("DossierMustFix"));
            Assert.True(composer.IsMustFix);
            session.Capture("dossier-3-comment-with-evidence.png");

            // Ctrl+Enter adds it to the review; the Dossier lists it under the member.
            IInputElement? focusedBefore = session.Window.FocusManager?.GetFocusedElement();
            await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Control);
            await Fixture.PumpAsync(30);
            Assert.True(pr.PendingComments.Count == 1, $"focused={focusedBefore} {(focusedBefore as Control)?.Name} error={composer.Error} submit={pr.IsSubmitOpen} drafts={pr.Drafts.Count}");
            Assert.Null(pr.Dossier.DossierComposer);
            Assert.True(pr.PendingComments[0].IsMustFix);
            Assert.StartsWith("**Must fix:** The signature changed", fixture.Pending.Comments[0].Body);
            Assert.True(pr.Dossier.DossierDrafts.Count == 1, $"dossier={pr.Dossier.DossierTitle} current={pr.CurrentMember?.Name} caret={session.Editor.TextEditor.TextArea.Caret.Line} comment line={pr.PendingComments[0].Line}");
            Assert.True(pr.PendingComments[0].IsAtCaret);

            // R: the Review tab. The member's check is done now that a comment says so; the comment quotes its line.
            session.Window.Focus();
            await session.PressAsync(PhysicalKey.R);
            Assert.True(pr.IsReviewTab);
            Assert.True(pr.IsTrayOpen);
            Assert.Contains(pr.ReviewChecks, c => c.IsDone && c.Text.StartsWith("IOrderService.SaveAsync:", StringComparison.Ordinal));
            ReviewDraftGroupViewModel group = Assert.Single(pr.ReviewGroups);
            PendingCommentViewModel comment = Assert.Single(group.Comments);
            Assert.Contains("SaveAsync", comment.Quote);
            Assert.True(session.Find<Views.ReviewPaneView>("ReviewPane").IsEffectivelyVisible);
            Assert.False(session.Find<Views.InspectorView>("Inspector").IsEffectivelyVisible);
            Assert.DoesNotContain("`", comment.Headline, StringComparison.Ordinal);
            Assert.Contains(pr.Threads, t => t.Summary.StartsWith("Must fix: The signature changed to SaveAsync(", StringComparison.Ordinal));
            MarkdownView body = session.Window.GetVisualDescendants().OfType<Markdown.MarkdownView>().First(v => v.Name == "PendingBody");
            Assert.True(body.IsEffectivelyVisible);
            session.Capture("dossier-4-review-tab.png");

            // Ctrl+Enter: the submit dialog, on the verdict the labels suggest: a Must fix suggests Request changes.
            await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.True(pr.IsSubmitOpen);
            Assert.Equal(ReviewEvent.RequestChanges, pr.SubmitVerdict);
            Assert.Equal("Suggested: Request changes, because a comment is marked Must fix. You choose.", pr.SuggestionText);
            Assert.Equal("Requesting changes", pr.VerdictHeading);
            Assert.Equal("Submit 1 comment", pr.SubmitButtonLabel);
            await Fixture.PumpAsync(10);
            Assert.Same(session.Find<TextBox>("SubmitSummary"), session.Window.FocusManager?.GetFocusedElement());
            pr.ReviewSummary = "The retry change is fine; one caller needs a look.";
            pr.InsertCommentList();
            Assert.Contains("- **Must fix** · `IOrderService.cs:", pr.ReviewSummary);
            await Fixture.PumpAsync(10);
            session.Capture("dossier-5-submit.png");

            // Esc goes back with nothing lost; Ctrl+Enter twice submits.
            await session.PressAsync(PhysicalKey.Escape);
            Assert.False(pr.IsSubmitOpen);
            Assert.Single(pr.PendingComments);
            session.Window.Focus();
            await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Control);
            Assert.True(pr.IsSubmitOpen);
            await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Control);
            await Fixture.WaitUntilAsync(() => fixture.SubmittedReviews.Count == 1);
            SubmitReviewRequest submitted = fixture.SubmittedReviews.Single();
            Assert.Equal(ReviewEvent.RequestChanges, submitted.Event);
            Assert.StartsWith("The retry change is fine", submitted.Body);
            await Fixture.WaitUntilAsync(() => !pr.IsSubmitOpen);
            Assert.True(pr.IsDossierTab);
        }
        finally
        {
            try
            {
                Directory.Delete(head, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
