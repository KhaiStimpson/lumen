using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>
/// The window chrome on Windows (Avalonia 12 draws it in the extended client area): our caption buttons only, no second
/// title, and a title bar that is the system drag area with its controls opted out. The headless platform draws no
/// decorations, so these check the theme and the roles rather than a real window.
/// </summary>
public sealed class WindowChromeTests
{
    [AvaloniaFact]
    public void TheDecorationsThemeBuildsOnlyMinimiseMaximiseAndClose()
    {
        ControlTheme theme = Assert.IsType<ControlTheme>(Application.Current!.FindResource("GaugeWindowDecorations"));
        IWindowDrawnDecorationsTemplate template = Assert.IsAssignableFrom<IWindowDrawnDecorationsTemplate>(
            theme.Setters.OfType<Setter>().Single(s => s.Property == WindowDrawnDecorations.TemplateProperty).Value);
        WindowDrawnDecorationsContent content = template.Build().Result;

        Control overlay = Assert.IsAssignableFrom<Control>(content.Overlay);
        List<Button> buttons = overlay.GetLogicalDescendants().OfType<Button>().ToList();
        Assert.Equal(["PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton"], buttons.Select(b => b.Name));
        Assert.Equal(
            [WindowDecorationsElementRole.MinimizeButton, WindowDecorationsElementRole.MaximizeButton, WindowDecorationsElementRole.CloseButton],
            buttons.Select(WindowDecorationProperties.GetElementRole));

        // A non-focusable caption button never raises Click on Windows.
        ControlTheme captionTheme = Assert.IsType<ControlTheme>(Application.Current!.FindResource("GaugeCaptionButton"));
        Assert.DoesNotContain(captionTheme.Setters.OfType<Setter>(), s => s.Property == InputElement.FocusableProperty);
        Assert.All(buttons, b => Assert.Same(captionTheme, b.Theme));

        // No title text: the title bar shows ours.
        Assert.Empty(overlay.GetLogicalDescendants().OfType<TextBlock>());
        Assert.Null(content.Underlay);
    }

    [AvaloniaFact]
    public void TheTitleBarDragsAndItsControlsStayClickable()
    {
        MainWindowViewModel vm = new(new GrpcLikeReviewSource(Fixture.CreateSource()), new AppSettings(),
            Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json"));
        MainWindow window = new() { DataContext = vm };
        window.Show();
        try
        {
            Assert.Same(Application.Current!.FindResource("GaugeWindowDecorations"), window.WindowDecorationsTheme);
            Grid titleBar = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "TitleBar");
            Assert.Equal(WindowDecorationsElementRole.TitleBar, WindowDecorationProperties.GetElementRole(titleBar));
            Assert.NotNull(titleBar.Background);

            // Every control on the bar opts out of dragging; labels and the logo don't, so they drag.
            List<Control> controls = titleBar.GetVisualDescendants().Where(v => v is Button or TextBox).Cast<Control>().ToList();
            Assert.NotEmpty(controls);
            Assert.All(controls, c => Assert.Contains(c.GetSelfAndVisualAncestors().TakeWhile(a => a != titleBar),
                a => WindowDecorationProperties.GetElementRole(a) == WindowDecorationsElementRole.User));

            // The caption buttons' column matches the three 46 px buttons.
            Assert.Equal(138, titleBar.ColumnDefinitions[^1].Width.Value);

            // 32 px, and only the product (icon and name) and the Search button that opens the palette.
            Assert.Equal(32, window.ExtendClientAreaTitleBarHeightHint);
            Assert.Equal(32, ((Grid)window.Content!).RowDefinitions[0].Height.Value);
            Assert.Equal(["PaletteButton"], controls.OfType<Button>().Select(b => b.Name));
            Assert.Equal("Review", titleBar.GetVisualDescendants().OfType<TextBlock>().First().Text);
            Assert.Single(titleBar.GetVisualDescendants().OfType<Image>());
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void CaptionGlyphsGoQuietWhenTheWindowIsInactiveAndPressedIsBg4()
    {
        ControlTheme captionTheme = Assert.IsType<ControlTheme>(Application.Current!.FindResource("GaugeCaptionButton"));
        Button caption = new() { Theme = captionTheme, Content = "x" };
        Window window = new() { Content = caption };
        window.Show();
        try
        {
            static IBrush Brush(string key) => Assert.IsAssignableFrom<IBrush>(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key));

            Assert.Same(Brush("Gauge.Fg2"), caption.Foreground);
            caption.Classes.Add("inactive");
            Assert.Same(Brush("Gauge.Fg3"), caption.Foreground);

            ((IPseudoClasses)caption.Classes).Add(":pressed");
            Assert.Same(Brush("Gauge.Bg4"), caption.Background);
        }
        finally
        {
            window.Close();
        }
    }
}
