using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Lumen.App.ViewModels;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>The Sagaro keys (standard section 10): G-chords, F6, and back and forward through selections.</summary>
public sealed class KeyboardStandardTests
{
    [AvaloniaFact]
    public async Task GThenALetterGoesToAViewOnlyWithinTheChordWindow()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFiles();

        await session.PressAsync(PhysicalKey.G);
        await session.PressAsync(PhysicalKey.S);
        Assert.True(pr.IsSlicesNav);

        await session.PressAsync(PhysicalKey.G);
        await session.PressAsync(PhysicalKey.C);
        Assert.Equal(PullRequestTab.Commits, pr.Tab);

        // Too slow: the second key is just itself.
        await session.PressAsync(PhysicalKey.G);
        await Task.Delay(1300);
        await session.PressAsync(PhysicalKey.K);
        Assert.Equal(PullRequestTab.Commits, pr.Tab);

        await session.PressAsync(PhysicalKey.G);
        await session.PressAsync(PhysicalKey.I);
        Assert.True(session.ViewModel.IsHome);
    }

    [AvaloniaFact]
    public async Task GInTheInboxFilterIsJustALetter()
    {
        await using AppSession session = await AppSession.OpenAsync();
        await session.ViewModel.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);
        TextBox filter = session.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "Filter");
        Assert.True(filter.Focus());

        session.Window.KeyTextInput("g");
        await session.PressAsync(PhysicalKey.G);
        await Fixture.PumpAsync();
        Assert.True(session.ViewModel.IsHome);
        Assert.Contains("g", session.ViewModel.Home.QueryText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task AAndShiftAStepThroughFlagsAndPlainGNoLongerDoes()
    {
        // The sliced Razor Pages change, with its planted flags.
        await using AppSession session = await AppSession.OpenAsync(
            fixtureDirectory: Path.Combine(AppContext.BaseDirectory, "fixtures", "razor-pages-app-pr"));
        PullRequestViewModel pr = session.PullRequest;
        await Fixture.WaitUntilAsync(() => pr.Slices.HasFlags);
        FlagViewModel? before = pr.Slices.CurrentFlag;

        await session.PressAsync(PhysicalKey.G);
        await Task.Delay(1300);
        await Fixture.PumpAsync();
        Assert.Same(before, pr.Slices.CurrentFlag);

        await session.PressAsync(PhysicalKey.A);
        await Fixture.WaitUntilAsync(() => pr.Slices.CurrentFlag is not null && pr.Slices.CurrentFlag != before);
        FlagViewModel? next = pr.Slices.CurrentFlag;
        await session.PressAsync(PhysicalKey.A, RawInputModifiers.Shift);
        await Fixture.WaitUntilAsync(() => pr.Slices.CurrentFlag != next);
    }

    [AvaloniaFact]
    public async Task F6MovesThroughTheListTheCodeAndTheInspector()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestView view = session.Window.GetVisualDescendants().OfType<PullRequestView>().Single();
        Border rail = view.FindControl<Border>("NavRail")!;
        rail.GetVisualDescendants().OfType<InputElement>().First(c => c.Focusable && c.IsEffectivelyVisible).Focus();

        Control list = view.FindControl<Grid>("Layout")!.Children.OfType<Border>().First();
        Border code = view.FindControl<Border>("CodeSurface")!;
        Border inspector = view.FindControl<Border>("RightPane")!;

        await session.PressAsync(PhysicalKey.F6);
        Assert.True(IsWithin(session, list));
        await session.PressAsync(PhysicalKey.F6);
        Assert.True(IsWithin(session, code));
        await session.PressAsync(PhysicalKey.F6);
        Assert.True(IsWithin(session, inspector));
        await session.PressAsync(PhysicalKey.F6, RawInputModifiers.Shift);
        Assert.True(IsWithin(session, code));
    }

    [AvaloniaFact]
    public async Task AltLeftGoesBackToTheInboxRowSelectedBefore()
    {
        await using AppSession session = await AppSession.OpenAsync();
        await session.ViewModel.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);
        InboxViewModel inbox = session.ViewModel.Home;
        string first = inbox.Selected!.Row.Key;

        await session.PressAsync(PhysicalKey.J);
        string second = inbox.Selected!.Row.Key;
        Assert.NotEqual(first, second);

        await session.PressAsync(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.Equal(first, inbox.Selected!.Row.Key);
        await session.PressAsync(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Assert.Equal(second, inbox.Selected!.Row.Key);
    }

    private static bool IsWithin(AppSession session, Control pane) =>
        session.Window.FocusManager?.GetFocusedElement() is Visual focused && (focused == pane || pane.IsVisualAncestorOf(focused));
}
