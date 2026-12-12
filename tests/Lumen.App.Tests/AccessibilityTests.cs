using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.VisualTree;
using Lumen.App.Services;
using Lumen.App.ViewModels;

namespace Lumen.App.Tests;

/// <summary>Sagaro standard section 13: every control has a name, and contrast themes use the system's colours.</summary>
public sealed class AccessibilityTests
{
    [AvaloniaFact]
    public async Task EveryFocusableControlOnTheMainScreensHasAName()
    {
        await using AppSession session = await AppSession.OpenAsync();
        List<string> missing = [.. Unnamed(session.Window).Select(c => $"review: {Describe(c)}")];

        await session.ViewModel.GoHomeCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);
        missing.AddRange(Unnamed(session.Window).Select(c => $"inbox: {Describe(c)}"));

        await session.ViewModel.OpenSettingsAsync(SettingsSection.Appearance);
        await Fixture.PumpAsync(5);
        missing.AddRange(Unnamed(session.Window).Select(c => $"settings: {Describe(c)}"));

        await session.ViewModel.OpenSettingsAsync(SettingsSection.About);
        await Fixture.PumpAsync(5);
        missing.AddRange(Unnamed(session.Window).Select(c => $"about: {Describe(c)}"));

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing.Distinct()));
    }

    [Fact]
    public void AContrastThemeMapsSelectionFocusAndBordersToTheSystemColours()
    {
        HighContrast.SystemColors system = new(Colors.Black, Colors.White, Colors.Cyan, Colors.Black, Colors.Yellow, Colors.Gray);
        ResourceDictionary resources = HighContrast.Build(system);

        Assert.Equal(Colors.Cyan, resources["Gauge.Sel.Color"]);
        Assert.Equal(Colors.Black, resources["Gauge.SelFg.Color"]);
        Assert.Equal(Colors.Cyan, resources["Gauge.Accent.Color"]);
        Assert.Equal(Colors.Yellow, resources["Gauge.LineCtl.Color"]);
        Assert.Equal(Colors.Cyan, ((ISolidColorBrush)resources["Gauge.Bg4"]!).Color);
    }

    private static IEnumerable<Control> Unnamed(Window window) =>
        window.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton or TextBox or ComboBox && c.Focusable && c.IsEffectivelyVisible)
            .Where(c => string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)) && !HasText(c) && AutomationProperties.GetLabeledBy(c) is null);

    private static bool HasText(Control control) =>
        control is ContentControl { Content: string text } && text.Trim().Length > 0
        || control is TextBox { Text.Length: > 0 }
        || control is TextBox { PlaceholderText.Length: > 0 }
        || control.GetVisualDescendants().OfType<TextBlock>().Any(t => !string.IsNullOrWhiteSpace(t.Text) || t.Inlines?.Count > 0);

    private static string Describe(Control control) =>
        $"{control.GetType().Name} {control.Name ?? "(no name)"} in {control.GetVisualAncestors().OfType<Control>().FirstOrDefault(a => a.Name is not null)?.Name}";
}
