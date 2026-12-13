using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Diff upgrades, the fast model's connection and the walkthrough.</summary>
public sealed class DiffUpgradeAndWalkthroughTests
{

    [AvaloniaFact]
    public async Task SplitViewPairsTheSidesAndIsRemembered()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        await pr.SelectFileAsync(pr.Files.Single(f => f.Path.EndsWith("LegacyCsvImporter.cs", StringComparison.Ordinal)));

        await session.PressAsync(PhysicalKey.S);
        await Fixture.PumpAsync(10);

        Assert.True(pr.IsSplitView);
        SplitDiffView split = session.Find<SplitDiffView>("SplitEditor");
        Assert.True(split.IsEffectivelyVisible);
        Assert.False(session.Find<DiffEditor>("Editor").IsVisible);
        (DiffDocument left, DiffDocument right) = (split.Left.Diff!, split.Right.Diff!);
        Assert.Equal(left.Rows.Count, right.Rows.Count);
        Assert.DoesNotContain(left.Rows, r => r.Kind == DiffRowKind.Added);
        Assert.DoesNotContain(right.Rows, r => r.Kind == DiffRowKind.Removed);
        Assert.Contains(left.Rows, r => r.Kind == DiffRowKind.Filler);

        // Removed line 32 sits beside its replacement.
        int removedAt = left.DocumentLineForOldLine(32)!.Value;
        Assert.Equal(DiffRowKind.Added, right.RowAt(removedAt)!.Kind);

        // The outdated thread's card is on the head side with a spacer opposite.
        ThreadViewModel thread = pr.Threads.Single(t => t.IsOutdated);
        Assert.NotNull(right.CardLine(thread.CardId));
        Assert.Equal(right.CardLine(thread.CardId), left.CardLine("spacer:" + thread.CardId));
        session.Capture("28-split.png");

        Assert.True(AppSettings.Load(session.SettingsPath).SplitView);
        await session.PressAsync(PhysicalKey.S);
        Assert.False(pr.IsSplitView);
        Assert.False(AppSettings.Load(session.SettingsPath).SplitView);
    }

    [Fact]
    public void SplitKeepsCardsOnTheirSideWithSpacersOpposite()
    {
        FileDiff diff = new()
        {
            Path = "a.cs",
            Hunks =
            {
                new DiffHunk
                {
                    OldStart = 1, OldCount = 3, NewStart = 1, NewCount = 3, Header = "@@ -1,3 +1,3 @@",
                    Lines =
                    {
                        new DiffLine { Kind = DiffLineKind.Context, OldNumber = 1, NewNumber = 1, Text = "a" },
                        new DiffLine { Kind = DiffLineKind.Removed, OldNumber = 2, Text = "b" },
                        new DiffLine { Kind = DiffLineKind.Removed, OldNumber = 3, Text = "c" },
                        new DiffLine { Kind = DiffLineKind.Added, NewNumber = 2, Text = "B" },
                    },
                },
            },
        };
        DiffDocument unified = DiffDocument.Build(diff, [new CardAnchor("old", LineSide.Left, 3), new CardAnchor("new", LineSide.Right, 2)]);

        SplitDocument split = unified.Split();

        // b pairs with B (whose card gets a spacer on the left); c has no partner, then its own card.
        Assert.Equal(["@@ -1,3 +1,3 @@", "a", "b", "￼", "c", "￼"], split.Left.Text.Split('\n'));
        Assert.Equal(["@@ -1,3 +1,3 @@", "a", "B", "￼", "", "￼"], split.Right.Text.Split('\n'));
        Assert.Equal("old", split.Left.RowAt(split.Left.CardLine("old")!.Value)!.CardId);
        Assert.Equal(split.Left.CardLine("old"), split.Right.CardLine("spacer:old"));
        Assert.Equal(split.Right.CardLine("new"), split.Left.CardLine("spacer:new"));
        Assert.Equal(DiffRowKind.Filler, split.Right.RowAt(split.Left.DocumentLineForOldLine(3)!.Value)!.Kind);
        Assert.Equal(split.Left.Rows.Count, split.Right.Rows.Count);
    }

    [AvaloniaFact]
    public async Task CtrlFFindsInTheFileAndEnterSteps()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;

        await session.PressAsync(PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(pr.Find.IsFindOpen);
        Assert.Same(session.Find<TextBox>("FindBox"), session.Window.FocusManager?.GetFocusedElement());

        session.Window.KeyTextInput("Dashboard");
        await Fixture.PumpAsync();
        Assert.True(pr.Find.FindMatches.Count > 3);
        Assert.Equal(0, pr.Find.FindIndex);
        Assert.Equal($"1 of {pr.Find.FindMatches.Count}", pr.Find.FindStatus);
        Assert.Equal(pr.Find.FindMatches, session.Find<DiffEditor>("Editor").FindMatches);
        session.Capture("29-find.png");

        await session.PressAsync(PhysicalKey.Enter);
        Assert.Equal(1, pr.Find.FindIndex);
        await session.PressAsync(PhysicalKey.Enter, RawInputModifiers.Shift);
        Assert.Equal(0, pr.Find.FindIndex);

        // Matches follow the file.
        await pr.SelectFileAsync(pr.Files.Single(f => f.Path.EndsWith("Program.cs", StringComparison.Ordinal)));
        Assert.All(pr.Find.FindMatches, m => Assert.Contains("Dashboard", pr.CurrentDiff!.Text.Split('\n')[m.DocumentLine - 1], StringComparison.OrdinalIgnoreCase));

        await session.PressAsync(PhysicalKey.Escape);
        Assert.False(pr.Find.IsFindOpen);
        Assert.Empty(pr.Find.FindMatches);
    }

    [AvaloniaFact]
    public async Task ThePaletteGoesToFilesPullRequestsAndActions()
    {
        await using AppSession session = await AppSession.OpenAsync();
        (MainWindowViewModel vm, PullRequestViewModel pr) = (session.ViewModel, session.PullRequest);

        await session.PressAsync(PhysicalKey.K, RawInputModifiers.Control);
        Assert.True(vm.Palette.IsOpen);
        Assert.Same(session.Find<TextBox>("GoToFile"), session.Window.FocusManager?.GetFocusedElement());

        session.Window.KeyTextInput("slug");
        await Fixture.PumpAsync(5);
        Assert.Equal("SlugHelper.cs", vm.Palette.Selected!.Title);
        Assert.Equal(PaletteItemKind.File, vm.Palette.Selected.Kind);
        session.Capture("30-palette.png");
        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.PumpAsync(5);
        Assert.False(vm.Palette.IsOpen);
        Assert.EndsWith("SlugHelper.cs", pr.SelectedFile!.Path, StringComparison.Ordinal);

        // ">" lists actions, each with its shortcut.
        vm.Palette.Query = ">split";
        PaletteItemViewModel split = Assert.Single(vm.Palette.Items);
        Assert.Equal(("Split view (side by side)", "S"), (split.Title, split.Shortcut));
        await vm.Palette.RunCommand.ExecuteAsync(null);
        Assert.True(pr.IsSplitView);

        // "#" lists pull requests from the inbox.
        vm.Palette.Query = "#timezone";
        Assert.Equal("#45 Fix timezone handling in recurring jobs", vm.Palette.Items.Single().Title);

        // Arrows move the selection.
        vm.Palette.Query = ">";
        PaletteItemViewModel first = vm.Palette.Selected;
        vm.Palette.Move(+1);
        Assert.NotSame(first, vm.Palette.Selected);
        vm.Palette.Close();
    }

    [AvaloniaFact]
    public async Task ThePaletteIsAModalThatTogglesWrapsAndGivesFocusBack()
    {
        await using AppSession session = await AppSession.OpenAsync();
        MainWindowViewModel vm = session.ViewModel;
        Assert.True(session.Find<DiffEditor>("Editor").TextEditor.TextArea.Focus());
        IInputElement? before = session.Window.FocusManager?.GetFocusedElement();

        // Ctrl+K opens it over the whole window, title bar included, 70px from the top and 600px wide.
        await session.PressAsync(PhysicalKey.K, RawInputModifiers.Control);
        Assert.True(vm.Palette.IsOpen);
        Panel overlay = session.Find<Panel>("PaletteOverlay");
        Assert.Equal(0, Grid.GetRow(overlay));
        Assert.Equal(2, Grid.GetRowSpan(overlay));
        Border card = session.Find<Border>("PaletteCard");
        Assert.Equal(600, card.Bounds.Width, 1);
        Assert.Equal(70, card.TranslatePoint(default, session.Window)!.Value.Y, 1);
        Assert.Equal(15, session.Find<TextBox>("GoToFile").FontSize);

        // This screen's commands come first, then the views, each with its G-chord; Open settings has Ctrl+,; the theme isn't a command.
        List<PaletteItemViewModel> items = [.. vm.Palette.Items];
        Assert.Equal(PaletteItemKind.Action, items[0].Kind);
        Assert.True(items[0].StartsGroup);
        Assert.True(items.FindIndex(i => i.Kind == PaletteItemKind.Action) < items.FindIndex(i => i.Kind == PaletteItemKind.View));
        Assert.Contains(items, i => (i.Title, i.Shortcut) == ("Slices", "G S"));
        Assert.Contains(items, i => (i.Title, i.Shortcut) == ("Feedback", "G B"));
        Assert.Contains(items, i => (i.Title, i.Shortcut) == ("Inbox", "G I"));
        vm.Palette.Query = ">settings";
        Assert.Contains(vm.Palette.Items, i => (i.Title, i.Shortcut) == ("Open settings", "Ctrl+,"));
        vm.Palette.Query = ">theme";
        Assert.DoesNotContain(vm.Palette.Items, i => i.Title.Contains("light", StringComparison.OrdinalIgnoreCase));

        // Down on the last option wraps to the first.
        vm.Palette.Query = ">";
        PaletteItemViewModel first = vm.Palette.Selected!;
        for (int i = 1; i < vm.Palette.Items.Count; i++)
        {
            vm.Palette.Move(+1);
        }

        await session.PressAsync(PhysicalKey.ArrowDown);
        Assert.Same(first, vm.Palette.Selected);

        // Ctrl+K again closes it, and focus is back on the editor.
        await session.PressAsync(PhysicalKey.K, RawInputModifiers.Control);
        await Fixture.PumpAsync(5);
        Assert.False(vm.Palette.IsOpen);
        Assert.Same(before, session.Window.FocusManager?.GetFocusedElement());

        // So does Escape.
        await session.PressAsync(PhysicalKey.K, RawInputModifiers.Control);
        Assert.True(vm.Palette.IsOpen);
        await session.PressAsync(PhysicalKey.Escape);
        await Fixture.PumpAsync(5);
        Assert.False(vm.Palette.IsOpen);
        Assert.Same(before, session.Window.FocusManager?.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task WIgnoresWhitespaceInTheDiffRequest()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;

        await session.PressAsync(PhysicalKey.W);
        await Fixture.WaitUntilAsync(() => session.Source.DiffRequests.LastOrDefault()?.IgnoreWhitespace == true);

        Assert.True(pr.IgnoreWhitespace);
        Assert.Equal(pr.SelectedFile!.Path, session.Source.DiffRequests.Last().Path);
    }

    [AvaloniaFact]
    public async Task DarkThemeRendersTheNewPanels()
    {
        Application app = Application.Current!;
        try
        {
            await using AppSession session = await AppSession.OpenAsync(viewer: "riley-review");
            PullRequestViewModel pr = session.PullRequest;
            await pr.GoToThreadAsync(pr.Threads.First(t => t.IsOpen));
            pr.IsTrayOpen = true;
            app.RequestedThemeVariant = ThemeVariant.Dark;
            await Fixture.PumpAsync(30);
            session.Capture("34-review-client-dark.png");
            pr.ShowTab(PullRequestTab.Conversation);
            await Fixture.PumpAsync(20);
            session.Capture("35-conversation-dark.png");
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
        }
    }
}
