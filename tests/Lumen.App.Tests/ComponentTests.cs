using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>Gauge components as the app draws them (Sagaro standard section 7).</summary>
public sealed class ComponentTests
{
    [AvaloniaFact]
    public async Task ComparedNumbersUseTabularNumerals()
    {
        await using AppSession session = await AppSession.OpenAsync();
        await session.ViewModel.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);
        InboxView inbox = session.Window.GetVisualDescendants().OfType<InboxView>().Single();

        TextBlock toRead = inbox.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "ToRead");
        Assert.Contains(toRead.FontFeatures!, f => f.Tag == "tnum");
    }

    [AvaloniaFact]
    public async Task GhostButtonsHaveALineCtlBorderAndThereIsOnePrimaryOnScreen()
    {
        await using AppSession session = await AppSession.OpenAsync();
        Button back = session.Find<Button>("NavBack");
        Assert.Equal(1, back.BorderThickness.Left);
        Assert.Same(session.Window.FindResource(session.Window.ActualThemeVariant, "Gauge.LineCtl"), back.BorderBrush);

        await session.ViewModel.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);
        int primaries = session.Window.GetVisualDescendants().OfType<Button>().Count(b => b.Classes.Contains("primary") && b.IsEffectivelyVisible);
        Assert.Equal(1, primaries);
    }

    [AvaloniaFact]
    public async Task APullRequestsOpenStateIsAPlainWord()
    {
        await using AppSession session = await AppSession.OpenAsync();
        IBrush neutral = (IBrush)session.Window.FindResource(session.Window.ActualThemeVariant, "Gauge.Fg2")!;
        TextBlock open = session.Window.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("open"))
            .Select(b => b.Child).OfType<TextBlock>().First();
        Assert.Same(neutral, open.Foreground);
    }
}
