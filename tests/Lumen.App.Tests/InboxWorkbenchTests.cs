using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The inbox workbench on the Contoso inbox fixture: the rail, the query field, facets, saved views and the inspector.</summary>
public sealed class InboxWorkbenchTests
{
    private static string ScreensDirectory => Path.Combine(AppContext.BaseDirectory, "screens");

    private static async Task<(MainWindow Window, MainWindowViewModel ViewModel, FixtureReviewSource Source, string SettingsPath)> ShowAsync(AppSettings? settings = null)
    {
        FixtureReviewSource source = Fixture.CreateSource();
        string settingsPath = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");
        MainWindowViewModel viewModel = new(source, settings ?? new AppSettings(), settingsPath);
        MainWindow window = new() { DataContext = viewModel, Width = 1480, Height = 920 };
        window.Show();
        await Fixture.WaitUntilAsync(() => !viewModel.Home.IsLoading && viewModel.Home.Rows.Count == 7);
        await Fixture.PumpAsync(10);
        return (window, viewModel, source, settingsPath);
    }

    private static void Capture(MainWindow window, string name)
    {
        Directory.CreateDirectory(ScreensDirectory);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using WriteableBitmap? frame = window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(ScreensDirectory, name), new PngBitmapEncoderOptions());
    }

    private static async Task PressAsync(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        await Fixture.PumpAsync();
    }

    private static List<string> Listed(InboxViewModel inbox) => [.. inbox.VisibleRows.Select(r => r.Row.Reference.Length > 0 ? r.Row.Reference : r.Title)];

    [AvaloniaFact]
    public async Task TheSelectionIsWarmedOnceItSettlesAndPassingRowsAreNot()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource source, string _) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;

            // The first selection settles and is warmed: more than once if the list was still arriving on a slow machine.
            await Fixture.WaitUntilAsync(() => source.Prepared.Count > 0);
            await Fixture.PumpForAsync(InboxViewModel.PrepareDelay * 2);
            int warmed = source.Prepared.Count;
            Assert.Equal(("contoso", "shop", 42), (source.Prepared[0].Owner, source.Prepared[0].Name, source.Prepared[0].Number));

            // Moving straight past a row warms only the row the selection stops on.
            inbox.MoveSelection(+1);
            inbox.MoveSelection(+1);
            string stoppedOn = inbox.Selected!.Row.Reference;
            await Fixture.WaitUntilAsync(() => source.Prepared.Count > warmed);
            await Task.Delay(InboxViewModel.PrepareDelay * 2);
            await Fixture.PumpAsync(10);
            PullRequestRef stopped = Assert.Single(source.Prepared.Skip(warmed));
            Assert.Equal(stoppedOn, $"{stopped.Owner}/{stopped.Name}#{stopped.Number}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheRailCountsEveryViewAndTheListStartsWithEverythingGroupedByWhoseTurn()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource _, string _) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;
            Assert.Equal(
                [("Waiting on me", 2), ("Mine", 3), ("Watched", 2), ("All followed", 7), ("Local branches", 2)],
                inbox.BuiltInViews.Select(v => (v.Name, v.Count)));
            Assert.True(inbox.BuiltInViews.Single(v => v.Name == "All followed").IsCurrent);
            Assert.Equal([("shop", 4), ("review-tools", 1)], inbox.Repositories.Select(r => (r.Name, r.Count)));
            Assert.Equal(["Review requested", "Mine", "Watched", "Local branches"], inbox.Entries.OfType<InboxGroupViewModel>().Select(g => g.Title));
            Assert.Equal("7 items", inbox.ResultLabel);

            // Starts with a record selected; the inspector shows what is inside it before it is opened.
            InboxInspectorViewModel inspector = inbox.Inspector!;
            Assert.Equal("contoso/shop#42", inspector.Row.Reference);
            Assert.Equal("2,356 of 3,097 lines need reading.", inspector.Verdict);
            Assert.Equal(["1 · Orders / Edit", "2 · Orders / Index", "3 · Shared", "4 · Unlinked · nothing uses it"], inspector.Slices.Select(s => s.Label));
            Assert.Equal(["Query filters bypassed", "Antiforgery switched off"], inspector.Flags.Select(f => f.KindLabel));
            Assert.Equal("DashboardService.cs:31", inspector.Flags[0].Location);
            Assert.Equal("✕ Checks failing", inspector.ChecksLabel);
            Assert.True(window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "InspectorTitle").IsEffectivelyVisible);
            Application app = Avalonia.Application.Current!;
            try
            {
                app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                await Fixture.PumpAsync(20);
                Capture(window, "44-inbox-workbench-dark.png");
            }
            finally
            {
                app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                await Fixture.PumpAsync(5);
            }

            // An unanalysed row says so instead of guessing.
            inbox.MoveSelection(+1);
            Assert.Equal("contoso/shop#45", inbox.Selected!.Row.Reference);
            Assert.Equal("Not analysed yet: 60 changed lines.", inbox.Inspector!.Verdict);
            Assert.False(inbox.Inspector.HasSlices);
            Capture(window, "40-inbox-workbench.png");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TypingFiltersAsYouGoAndFinishedTermsBecomeChips()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource _, string _) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;
            inbox.QueryText = "timezone";
            Assert.Equal(["contoso/shop#45"], Listed(inbox));
            Assert.Equal("1 of 7", inbox.ResultLabel);
            Assert.Contains(inbox.VisibleRows.Single().TitleParts, p => p.IsMatch && p.Text == "timezone");

            // A finished key:value word turns into a chip when a space follows; free text stays.
            inbox.QueryText = "repo:shop recurring ";
            Assert.Equal(["repo:shop"], inbox.Chips.Select(c => c.Text));
            Assert.Equal("recurring ", inbox.QueryText);
            Assert.Equal("repo:shop recurring", inbox.Query);
            Assert.Equal(["contoso/shop#45"], Listed(inbox));

            // Backspace in an empty field removes the last chip; Esc clears text, then the query.
            inbox.QueryText = "";
            Assert.True(inbox.RemoveLastChip());
            Assert.Empty(inbox.Chips);
            inbox.SetQuery("repo:shop checks:failing contact");
            Assert.True(inbox.ClearStep());
            Assert.Equal("repo:shop checks:failing", inbox.Query);
            Assert.True(inbox.ClearStep());
            Assert.Equal("", inbox.Query);
            Assert.Equal(7, inbox.VisibleRows.Count());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task SuggestionsOfferValuesThatExistWithCountsAndTabCompletesThem()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource _, string _) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;
            inbox.SetQuery("repo:shop");
            inbox.SetFilterFocused(true);
            inbox.QueryText = "checks:";

            Assert.True(inbox.IsSuggesting);
            Assert.Equal("checks: · within repo:shop", inbox.SuggestionHeader);
            Assert.Equal([("failing", "1"), ("passing", "2"), ("none", "1")], inbox.Suggestions.Select(s => (s.Label, s.CountLabel)));
            Capture(window, "41-inbox-suggestions.png");

            inbox.MoveSuggestion(+1);
            Assert.True(inbox.AcceptSelectedSuggestion());
            Assert.Equal(["repo:shop", "checks:passing"], inbox.Chips.Select(c => c.Text));
            Assert.Equal(["contoso/shop#45", "contoso/shop#40"], Listed(inbox));

            // A key with no colon yet offers keys.
            inbox.QueryText = "to";
            Assert.Contains(inbox.Suggestions, s => s.IsKey && s.Insert == "toread:");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AnalysisTermsPutUnanalysedRowsUnderCantTellYetAndAnEmptyResultOffersWhatToDrop()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource _, string _) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;
            inbox.SetQuery("toread:<1000");
            Assert.Equal("1 of 7 · 4 can't tell yet", inbox.ResultLabel);
            List<InboxGroupViewModel> groups = inbox.Entries.OfType<InboxGroupViewModel>().ToList();
            Assert.Equal(["Mine", "Can't tell yet"], groups.Select(g => g.Title));
            Assert.Contains("toread:<1000", groups[1].Hint, StringComparison.Ordinal);
            Assert.Equal(4, inbox.VisibleRows.Count(r => r.CantTell));

            inbox.SetQuery("repo:review-tools checks:failing");
            Assert.True(inbox.HasNoMatches);
            Assert.Equal(["− repo:review-tools · 1", "− checks:failing · 1"], inbox.Relaxations.Select(r => r.Label));
            Assert.True(window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "NoMatches").IsEffectivelyVisible);
            inbox.Relaxations[0].ApplyCommand.Execute(null);
            Assert.Equal("checks:failing", inbox.Query);
            Assert.Equal(["contoso/shop#42"], Listed(inbox));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FacetsAndTogglesWriteTheSameTokensAndTheRailFollowsTheQuery()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource _, string _) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;
            FacetViewModel checks = inbox.Facets.Single(f => f.Key == "checks");
            checks.Refresh();
            Assert.Equal([("failing", "1"), ("pending", "1"), ("passing", "2"), ("none", "3")], checks.Options.Select(o => (o.Value, o.CountLabel)));
            checks.Options[0].ToggleCommand.Execute(null);
            checks.Options.Single(o => o.Value == "pending").ToggleCommand.Execute(null);
            Assert.Equal("checks:failing,pending", inbox.Query);
            Assert.True(checks.IsActive);
            Assert.Equal("2", checks.ValueLabel);

            inbox.HideBots = true;
            inbox.UnreadOnly = true;
            Assert.Equal("checks:failing,pending -is:bot is:unread", inbox.Query);
            Assert.Equal(["contoso/shop#42"], Listed(inbox));

            inbox.ApplyRailCommand.Execute(inbox.BuiltInViews.Single(v => v.Name == "Local branches"));
            Assert.Equal("is:local", inbox.Query);
            Assert.True(inbox.BuiltInViews.Single(v => v.Name == "Local branches").IsCurrent);
            Assert.Equal(["feature/ai-change", "claude/refactor-pricing-rules"], Listed(inbox));

            inbox.GroupBy = InboxGroupBy.Repository;
            inbox.SetQuery("");
            Assert.Equal(["billing", "contoso-shop", "contoso/review-tools", "contoso/shop"], inbox.Entries.OfType<InboxGroupViewModel>().Select(g => g.Title));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task AQueryIsSavedAsAViewKeptBesideWatchedRepositoriesAndRemembered()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource source, string settingsPath) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;
            inbox.SetQuery("repo:shop checks:failing,pending");
            await PressAsync(window, PhysicalKey.S, RawInputModifiers.Control);
            Assert.True(inbox.IsSaveViewOpen);
            Assert.Equal("repo: shop", inbox.SaveViewName);
            inbox.SaveViewName = "Shop in trouble";
            await inbox.ConfirmSaveViewCommand.ExecuteAsync(null);

            Assert.False(inbox.IsSaveViewOpen);
            Assert.Equal("Saved as “Shop in trouble”.", inbox.Notice);
            SavedInboxView saved = (await source.GetInboxSettingsAsync(CancellationToken.None)).SavedViews.Single();
            Assert.Equal(("Shop in trouble", "repo:shop checks:failing,pending"), (saved.Name, saved.Query));
            RailItemViewModel item = inbox.SavedViews.Single();
            Assert.Equal((1, true, true), (item.Count, item.IsCurrent, item.HasUnread));
            Capture(window, "42-inbox-saved-view.png");
            Application app = Avalonia.Application.Current!;
            try
            {
                app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                await Fixture.PumpAsync(20);
                Capture(window, "43-inbox-saved-view-dark.png");
            }
            finally
            {
                app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
                await Fixture.PumpAsync(5);
            }

            // Editing watched repositories keeps saved views.
            await vm.OpenSettingsAsync(SettingsSection.Inbox);
            vm.InboxSettings.NewRepository = "contoso/review-tools";
            await vm.InboxSettings.AddCommand.ExecuteAsync(null);
            Assert.Single((await source.GetInboxSettingsAsync(CancellationToken.None)).SavedViews);
            vm.CloseSettingsCommand.Execute(null);

            // A duplicate name is refused; renaming and deleting work.
            inbox.SetQuery("is:draft");
            inbox.OpenSaveViewCommand.Execute(null);
            inbox.SaveViewName = "Drafts";
            await inbox.ConfirmSaveViewCommand.ExecuteAsync(null);
            inbox.RenameViewCommand.Execute(inbox.SavedViews.Single(v => v.Name == "Drafts"));
            inbox.SaveViewName = "shop in TROUBLE";
            await inbox.ConfirmSaveViewCommand.ExecuteAsync(null);
            Assert.NotNull(inbox.SaveViewError);
            inbox.SaveViewName = "My drafts";
            await inbox.ConfirmSaveViewCommand.ExecuteAsync(null);
            Assert.Equal(["Shop in trouble", "My drafts"], inbox.SavedViews.Select(v => v.Name));
            await inbox.DeleteViewCommand.ExecuteAsync(inbox.SavedViews[0]);
            Assert.Equal(["My drafts"], (await source.GetInboxSettingsAsync(CancellationToken.None)).SavedViews.Select(v => v.Name));

            // The query, grouping and sort come back next time.
            inbox.SortBy = InboxSortBy.ToRead;
            AppSettings remembered = AppSettings.Load(settingsPath);
            Assert.Equal(("is:draft", "ToRead"), (remembered.InboxQuery, remembered.InboxSortBy));
            MainWindowViewModel again = new(source, remembered, settingsPath);
            Assert.Equal(("is:draft", InboxSortBy.ToRead), (again.Home.Query, again.Home.SortBy));
            again.Home.Dispose();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task KeysMoveOpenAndOpenAtASlice()
    {
        (MainWindow window, MainWindowViewModel vm, FixtureReviewSource source, string _) = await ShowAsync();
        try
        {
            InboxViewModel inbox = vm.Home;
            await PressAsync(window, PhysicalKey.Slash);
            TextBox filter = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Filter");
            Assert.True(filter.IsFocused);
            window.KeyTextInput("shop");
            await Fixture.PumpAsync();
            Assert.Equal("shop", inbox.Query);
            await PressAsync(window, PhysicalKey.Escape);
            await PressAsync(window, PhysicalKey.Escape);
            await PressAsync(window, PhysicalKey.Escape);
            Assert.Equal("", inbox.Query);
            Assert.False(filter.IsFocused);

            await PressAsync(window, PhysicalKey.J);
            Assert.Equal("contoso/shop#45", inbox.Selected!.Row.Reference);
            await PressAsync(window, PhysicalKey.K);
            Assert.Equal("contoso/shop#42", inbox.Selected!.Row.Reference);

            // 2: open the selected pull request at its second slice.
            await PressAsync(window, PhysicalKey.Digit2);
            PullRequestViewModel pr = vm.PullRequest!;
            Assert.Equal(42, pr.Ref.Number);
            Assert.Equal("s-other", pr.Slices.StartSliceId);
            await Fixture.WaitUntilAsync(() => !pr.IsAnalysing && pr.HasDetails);
            source.Publish(new PullRequestEvent { SlicesReady = SliceTests.Slices(pr) });
            await Fixture.WaitUntilAsync(() => pr.Slices.CurrentSlice is not null);
            Assert.Equal("s-other", pr.Slices.CurrentSlice!.Id);
            Assert.Null(pr.Slices.StartSliceId);

            await vm.GoHomeCommand.ExecuteAsync(null);
            await Fixture.PumpAsync();
            await PressAsync(window, PhysicalKey.Enter);
            Assert.Equal(42, vm.PullRequest!.Ref.Number);
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public void OnlyAFailingCheckIsColouredAndYourTurnIsBoldNotAWarning()
    {
        static InboxRowViewModel Row(InboxCheckState checks, InboxReviewState review, InboxRowSource source) =>
            new(new InboxRow { Key = "row", Checks = checks, Review = review, Source = source }, [], DateTimeOffset.UnixEpoch, false, _ => { }, _ => Task.CompletedTask);

        Assert.Equal("crit", Row(InboxCheckState.Failure, InboxReviewState.Awaiting, InboxRowSource.Watched).ChecksTone);
        Assert.Equal("", Row(InboxCheckState.Success, InboxReviewState.Approved, InboxRowSource.Watched).ChecksTone);
        Assert.Equal("", Row(InboxCheckState.Pending, InboxReviewState.Approved, InboxRowSource.Watched).ChecksTone);
        Assert.Equal("you", Row(InboxCheckState.Success, InboxReviewState.Awaiting, InboxRowSource.Requested).ReviewTone);
        Assert.Equal("", Row(InboxCheckState.Success, InboxReviewState.Approved, InboxRowSource.Requested).ReviewTone);
        Assert.Equal("", Row(InboxCheckState.Success, InboxReviewState.ChangesRequested, InboxRowSource.Watched).ReviewTone);
    }
}
