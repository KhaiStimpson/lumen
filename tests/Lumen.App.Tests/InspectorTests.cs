using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Lumen.App.Services;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>
/// The inspector (Sagaro standard section 3): one saved width for every view, reset by double-clicking its splitter,
/// at most half the window, and a sheet over the view below 1200px that Escape closes.
/// </summary>
public sealed class InspectorTests
{
    [AvaloniaFact]
    public async Task OneWidthServesEveryViewAndDoubleClickResetsIt()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestView view = session.Window.GetVisualDescendants().OfType<PullRequestView>().Single();
        ColumnDefinition column = view.FindControl<Grid>("Layout")!.ColumnDefinitions[4];
        GridSplitter splitter = view.FindControl<GridSplitter>("RightSplitter")!;
        Assert.Equal(360, column.ActualWidth, 1);

        await DragAsync(session, splitter, -60);
        Assert.Equal(420, column.ActualWidth, 1);
        Assert.Equal(420, AppSettings.Load(session.SettingsPath).InspectorWidth, 1);

        // The inbox's inspector follows.
        await session.ViewModel.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);
        InboxView inbox = session.Window.GetVisualDescendants().OfType<InboxView>().Single();
        Assert.Equal(420, inbox.FindControl<Grid>("InboxLayout")!.ColumnDefinitions[3].ActualWidth, 1);

        // Past half the window it stops.
        GridSplitter inboxSplitter = inbox.FindControl<GridSplitter>("InboxSplitter")!;
        await DragAsync(session, inboxSplitter, -1000);
        Assert.Equal(session.Window.Bounds.Width / 2, inbox.FindControl<Grid>("InboxLayout")!.ColumnDefinitions[3].ActualWidth, 1);

        // Double-clicking the splitter puts it back to 360.
        Point middle = inboxSplitter.TranslatePoint(new Point(2, 200), session.Window)!.Value;
        session.Window.MouseDown(middle, MouseButton.Left);
        session.Window.MouseUp(middle, MouseButton.Left);
        session.Window.MouseDown(middle, MouseButton.Left);
        session.Window.MouseUp(middle, MouseButton.Left);
        await Fixture.PumpAsync(5);
        Assert.Equal(360, inbox.FindControl<Grid>("InboxLayout")!.ColumnDefinitions[3].ActualWidth, 1);
        Assert.Equal(360, AppSettings.Load(session.SettingsPath).InspectorWidth, 1);
    }

    [AvaloniaFact]
    public async Task EscapeClosesTheSubmitDialogBeforeTheSheetUnderIt()
    {
        await using AppSession session = await AppSession.OpenAsync();
        session.Window.Width = 1100;
        await Fixture.PumpAsync(5);
        session.PullRequest.IsRightPaneOpen = true;
        session.PullRequest.OpenSubmit();
        await Fixture.PumpAsync(5);
        Assert.True(session.PullRequest.IsSubmitOpen);

        await session.PressAsync(PhysicalKey.Escape);

        Assert.False(session.PullRequest.IsSubmitOpen);
        Assert.True(session.PullRequest.IsRightPaneOpen);
    }

    [AvaloniaFact]
    public async Task EscapeReturnsFocusToWhereItWasForThisOpeningNotAnEarlierOne()
    {
        await using AppSession session = await AppSession.OpenAsync();
        session.Window.Width = 1100;
        await Fixture.PumpAsync(5);
        Control[] places = [.. session.Window.GetVisualDescendants().OfType<Button>().Where(b => b is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true }).Take(2)];
        places[0].Focus();
        session.PullRequest.IsRightPaneOpen = true;
        await Fixture.PumpAsync(5);
        session.PullRequest.IsRightPaneOpen = false;
        await Fixture.PumpAsync(5);

        places[1].Focus();
        session.PullRequest.IsRightPaneOpen = true;
        await Fixture.PumpAsync(5);
        await session.PressAsync(PhysicalKey.Escape);

        Assert.False(session.PullRequest.IsRightPaneOpen);
        Assert.Same(places[1], session.Window.FocusManager?.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task LeavingAPullRequestDropsItsToast()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestView view = session.Window.GetVisualDescendants().OfType<PullRequestView>().Single();
        session.PullRequest.Toast = "Copied";

        view.DataContext = null;

        // The toast's timer used to reach for whichever pull request was up when it ran out, or none.
        Assert.Null(session.PullRequest.Toast);
    }

    [AvaloniaFact]
    public async Task BelowTwelveHundredPixelsTheInspectorIsASheetThatEscapeCloses()
    {
        await using AppSession session = await AppSession.OpenAsync();
        await session.ViewModel.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);
        InboxView inbox = session.Window.GetVisualDescendants().OfType<InboxView>().Single();
        Border pane = inbox.FindControl<Border>("InboxInspectorPane")!;
        ColumnDefinition column = inbox.FindControl<Grid>("InboxLayout")!.ColumnDefinitions[3];

        session.Window.Width = 1200;
        await Fixture.PumpAsync(5);
        Assert.DoesNotContain("sheet", pane.Classes);
        Assert.True(pane.IsVisible);
        Assert.Equal(360, column.ActualWidth, 1);

        session.Window.Width = 1199;
        await Fixture.PumpAsync(5);
        Assert.Contains("sheet", pane.Classes);
        Assert.Equal(0, column.ActualWidth, 1);
        Assert.False(pane.IsVisible);

        // A click on a row opens the sheet over the list, 360px wide; Escape closes it and focus is back on the row.
        Button row = inbox.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("inbox"));
        row.Focus();
        Point at = row.TranslatePoint(new Point(40, 10), session.Window)!.Value;
        session.Window.MouseDown(at, MouseButton.Left);
        session.Window.MouseUp(at, MouseButton.Left);
        await Fixture.PumpAsync(5);
        Assert.True(pane.IsVisible);
        Assert.Equal(360, pane.Bounds.Width, 1);
        Assert.Equal(session.Window.Bounds.Width, pane.TranslatePoint(new Point(pane.Bounds.Width, 0), session.Window)!.Value.X, 1);

        await session.PressAsync(PhysicalKey.Escape);
        await Fixture.PumpAsync(5);
        Assert.False(pane.IsVisible);
        Assert.Same(row, session.Window.FocusManager?.GetFocusedElement());
    }

    private static async Task DragAsync(AppSession session, GridSplitter splitter, double dx)
    {
        Point origin = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, 200), session.Window)!.Value;
        session.Window.MouseDown(origin, MouseButton.Left);
        await Fixture.PumpAsync(2);
        session.Window.MouseMove(new Point(origin.X + (dx / 2), origin.Y));
        session.Window.MouseMove(new Point(origin.X + dx, origin.Y));
        await Fixture.PumpAsync(2);
        session.Window.MouseUp(new Point(origin.X + dx, origin.Y), MouseButton.Left);
        await Fixture.PumpAsync();
    }
}
