using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The real window, styles and editor on the headless platform, driven through the keyboard.</summary>
public sealed class MainWindowTests
{
    private static string ScreensDirectory => Path.Combine(AppContext.BaseDirectory, "screens");

    [AvaloniaFact]
    public async Task DraggingSplittersResizesPanesToAnyWidthAndSavesThem()
    {
        await using Session session = await Session.OpenAsync();
        PullRequestView view = session.Window.GetVisualDescendants().OfType<PullRequestView>().Single();
        ColumnDefinitions columns = view.FindControl<Grid>("Layout")!.ColumnDefinitions;
        ColumnDefinition left = columns[0];
        ColumnDefinition right = columns[4];
        GridSplitter leftSplitter = view.FindControl<GridSplitter>("LeftSplitter")!;
        GridSplitter rightSplitter = view.FindControl<GridSplitter>("RightSplitter")!;
        Assert.Equal(284, left.ActualWidth, 1);
        Assert.Equal(360, right.ActualWidth, 1);

        async Task DragAsync(GridSplitter splitter, double dx)
        {
            Point origin = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, 200), session.Window)!.Value;
            session.Window.MouseDown(origin, MouseButton.Left);
            await Fixture.PumpAsync(2);
            session.Window.MouseMove(new Point(origin.X + dx / 2, origin.Y));
            session.Window.MouseMove(new Point(origin.X + dx, origin.Y));
            await Fixture.PumpAsync(2);
            session.Window.MouseUp(new Point(origin.X + dx, origin.Y), MouseButton.Left);
            await Fixture.PumpAsync();
        }

        await DragAsync(leftSplitter, 150);
        Assert.Equal(434, left.ActualWidth, 1);

        await DragAsync(leftSplitter, -400);
        Assert.True(left.ActualWidth < 60, $"left pane should shrink well below the old 200px minimum, was {left.ActualWidth}");

        await DragAsync(rightSplitter, -200);
        Assert.Equal(560, right.ActualWidth, 1);

        AppSettings saved = AppSettings.Load(session.SettingsPath);
        Assert.Equal(left.ActualWidth, saved.LeftPaneWidth!.Value, 1);
        Assert.Equal(right.ActualWidth, saved.InspectorWidth, 1);
    }

    [AvaloniaFact]
    public async Task ClickingAFilesCheckboxMarksItViewedWithoutOpeningIt()
    {
        Directory.CreateDirectory(ScreensDirectory);
        await using Session session = await Session.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        // The file tree sits behind the nav rail's Files item; the review plan is the default list.
        pr.ShowFiles();
        await Fixture.PumpAsync(4);
        Assert.True(Find<RadioButton>(session.Window, "TabFiles").IsChecked);
        TreeView tree = Find<TreeView>(session.Window, "FileTree");
        CheckBox box = tree.GetVisualDescendants().OfType<CheckBox>()
            .First(c => c.IsEffectivelyVisible && c.DataContext is FileTreeNode { File: { } f } && f != pr.SelectedFile
                && c.TranslatePoint(default, tree) is { Y: >= 0 } p && p.Y + c.Bounds.Height <= tree.Bounds.Height);
        FileEntryViewModel file = ((FileTreeNode)box.DataContext!).File!;
        FileEntryViewModel? selected = pr.SelectedFile;

        async Task ClickAsync()
        {
            Point centre = box.TranslatePoint(new Point(box.Bounds.Width / 2, box.Bounds.Height / 2), session.Window)!.Value;
            session.Window.MouseDown(centre, MouseButton.Left);
            session.Window.MouseUp(centre, MouseButton.Left);
            await Fixture.PumpAsync();
        }

        await ClickAsync();
        Assert.True(file.IsViewed);
        Assert.True(box.IsChecked);
        Assert.Same(selected, pr.SelectedFile);
        Assert.Equal("1 / 75 viewed", pr.ViewedSummary);
        Capture(session.Window, "12-viewed-checkbox.png");

        await ClickAsync();
        Assert.False(file.IsViewed);
        Assert.False(box.IsChecked);
    }

    [AvaloniaFact]
    public async Task FullFileSegmentAndXToggleBetweenHunksAndTheWholeFile()
    {
        Directory.CreateDirectory(ScreensDirectory);
        await using Session session = await Session.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        RadioButton changes = Find<RadioButton>(session.Window, "ShowChanges");
        RadioButton full = Find<RadioButton>(session.Window, "ShowFullFile");
        DiffEditor editor = session.Window.GetVisualDescendants().OfType<Diff.DiffEditor>().First(e => e.Name == "Editor");
        Assert.True(changes.IsChecked);

        // A modified file with several hunks, so there is unchanged code between them to bring back.
        await pr.SelectFileAsync(pr.Files.First(f => f.Path == "src/Shop.Web/Program.cs"));
        await Fixture.PumpAsync();
        DiffDocument hunks = editor.Diff!;
        Assert.Contains(hunks.Rows, r => r.Kind == Diff.DiffRowKind.HunkHeader);

        async Task ClickAsync(Control control)
        {
            Point centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), session.Window)!.Value;
            session.Window.MouseDown(centre, MouseButton.Left);
            session.Window.MouseUp(centre, MouseButton.Left);
            await Fixture.PumpAsync();
        }

        await ClickAsync(full);
        Assert.True(pr.ShowFullFile);
        Assert.False(changes.IsChecked);
        Assert.DoesNotContain(editor.Diff!.Rows, r => r.Kind == Diff.DiffRowKind.HunkHeader);
        Assert.True(editor.Diff.Rows.Count > hunks.Rows.Count);
        Capture(session.Window, "13-full-file.png");

        await ClickAsync(changes);
        Assert.False(pr.ShowFullFile);
        Assert.Equal(hunks.Text, editor.Diff!.Text);

        // X flips it from the keyboard, and the segments follow both ways.
        await session.PressAsync(PhysicalKey.X);
        Assert.True(pr.ShowFullFile);
        Assert.True(full.IsChecked);
        await session.PressAsync(PhysicalKey.X);
        Assert.False(pr.ShowFullFile);
        Assert.True(changes.IsChecked);
        Assert.False(full.IsChecked);
    }

    [AvaloniaFact]
    public async Task SavedPaneWidthsAreRestoredAtStartup()
    {
        await using Session session = await Session.OpenAsync(new AppSettings { LeftPaneWidth = 410, InspectorWidth = 375 });
        PullRequestView view = session.Window.GetVisualDescendants().OfType<PullRequestView>().Single();
        Assert.Equal(410, view.FindControl<Grid>("Layout")!.ColumnDefinitions[0].ActualWidth, 1);
        Assert.Equal(375, view.FindControl<Grid>("Layout")!.ColumnDefinitions[4].ActualWidth, 1);
    }

    [AvaloniaFact]
    public async Task ShortcutsDoNotFireWhileATextBoxHasFocus()
    {
        await using Session session = await Session.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        FileEntryViewModel? file = pr.SelectedFile;

        // The palette's box: Ctrl+K opens the palette with it focused.
        session.Window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        session.Window.KeyReleaseQwerty(PhysicalKey.K, RawInputModifiers.Control);
        await Fixture.PumpAsync();
        TextBox? goToFile = session.Window.FindControl<TextBox>("GoToFile");
        Assert.NotNull(goToFile);
        Assert.Same(goToFile, session.Window.FocusManager?.GetFocusedElement());

        await session.PressAsync(PhysicalKey.Period);
        Assert.Same(file, pr.SelectedFile);
        await session.PressAsync(PhysicalKey.I);
        Assert.True(pr.IsRightPaneOpen);
    }

    [AvaloniaFact]
    public async Task EscapeLeavesTheTextBoxAndShortcutsWorkAgain()
    {
        await using Session session = await Session.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;

        // The palette's box: Ctrl+K opens the palette with it focused.
        session.Window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        session.Window.KeyReleaseQwerty(PhysicalKey.K, RawInputModifiers.Control);
        await Fixture.PumpAsync();
        TextBox? goToFile = session.Window.FindControl<TextBox>("GoToFile");
        Assert.NotNull(goToFile);
        FileEntryViewModel? file = pr.SelectedFile;
        await session.PressAsync(PhysicalKey.Period);
        Assert.Same(file, pr.SelectedFile);

        await session.PressAsync(PhysicalKey.Escape);
        Assert.IsNotType<TextBox>(session.Window.FocusManager?.GetFocusedElement());
        await session.PressAsync(PhysicalKey.Period);
        await Fixture.WaitUntilAsync(() => pr.SelectedFile != file);
    }

    [AvaloniaFact]
    public async Task SettingsAreModalAndEscapeClosesThem()
    {
        await using Session session = await Session.OpenAsync();
        (MainWindowViewModel vm, PullRequestViewModel pr) = (session.ViewModel, session.PullRequest);
        FileEntryViewModel? first = pr.SelectedFile;

        await vm.OpenReviewSettingsCommand.ExecuteAsync(null);
        await session.PressAsync(PhysicalKey.Period);
        Assert.Same(first, pr.SelectedFile);

        await session.PressAsync(PhysicalKey.Escape);
        Assert.False(vm.IsSettingsOpen);
        Assert.False(session.Window.FindControl<SettingsView>("SettingsPage")!.IsEffectivelyVisible);

        await session.PressAsync(PhysicalKey.Period);
        await Fixture.WaitUntilAsync(() => pr.SelectedFile != first);
    }

    [AvaloniaFact]
    public async Task CtrlCommaOpensSettingsAsAFullViewFromAnywhereAndBackReturns()
    {
        await using Session session = await Session.OpenAsync();
        (MainWindow window, MainWindowViewModel vm, PullRequestViewModel pr) = (session.Window, session.ViewModel, session.PullRequest);
        FileEntryViewModel? file = pr.SelectedFile;

        // From a text field too: the palette's box.
        window.KeyPressQwerty(PhysicalKey.K, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.K, RawInputModifiers.Control);
        await Fixture.PumpAsync();
        window.KeyPressQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.Comma, RawInputModifiers.Control);
        await Fixture.PumpAsync(5);
        Assert.True(vm.IsSettingsOpen);
        Assert.False(vm.Palette.IsOpen);
        Assert.Equal(SettingsSection.Appearance, vm.Section);

        // A full view over the working area, not a card: it covers everything under the title bar.
        SettingsView page = window.FindControl<SettingsView>("SettingsPage")!;
        Assert.Equal(window.Bounds.Width, page.Bounds.Width, 1);
        Assert.Equal(window.Bounds.Height - 32, page.Bounds.Height, 1);
        Assert.Equal(172, page.FindControl<Border>("SettingsRail")!.Bounds.Width, 1);

        await session.PressAsync(PhysicalKey.Escape);
        Assert.False(vm.IsSettingsOpen);
        Assert.Same(pr, vm.PullRequest);
        Assert.Same(file, pr.SelectedFile);
    }

    [AvaloniaFact]
    public async Task AboutShowsTheProductAndCopiesTheVersionInfo()
    {
        await using Session session = await Session.OpenAsync();
        (MainWindow window, MainWindowViewModel vm) = (session.Window, session.ViewModel);
        await vm.OpenSettingsAsync(SettingsSection.About);
        await Fixture.PumpAsync(5);

        AboutView about = window.FindControl<SettingsView>("SettingsPage")!.FindControl<AboutView>("About")!;
        Assert.True(about.IsEffectivelyVisible);
        Assert.Equal(240, about.FindControl<Border>("AboutLockup")!.Bounds.Width, 1);
        TextBlock title = about.FindControl<TextBlock>("AboutTitle")!;
        Assert.Equal(("Sagaro Review", 20.0, FontWeight.SemiBold), (title.Text, title.FontSize, title.FontWeight));

        about.FindControl<Button>("CopyVersionInfo")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Fixture.PumpAsync(5);
        string? copied = await window.Clipboard!.TryGetTextAsync();
        Assert.NotNull(copied);
        Assert.StartsWith($"Sagaro Review {vm.About.Version}", copied, StringComparison.Ordinal);
        Assert.Contains(System.Runtime.InteropServices.RuntimeInformation.OSDescription, copied, StringComparison.Ordinal);
        Assert.Contains(".NET", copied, StringComparison.Ordinal);
    }

    [Fact]
    public void TheVersionAndCommitComeFromTheInformationalVersion()
    {
        AboutViewModel about = new("1.4.0+3f2a9c1d0b7e6a5f4c3b2a1908f7e6d5c4b3a291");
        Assert.Equal(("1.4.0", "3f2a9c1"), (about.Version, about.Commit));
        Assert.Equal("Version 1.4.0 · 3f2a9c1", about.VersionLabel);
        Assert.Equal("Version 0.1.0", new AboutViewModel("0.1.0").VersionLabel);
    }

    [AvaloniaFact]
    public async Task AppearanceChangesThemeAndMotionAtOnce()
    {
        Application app = Application.Current!;
        try
        {
            await using Session session = await Session.OpenAsync();
            (MainWindow window, MainWindowViewModel vm) = (session.Window, session.ViewModel);
            await vm.OpenReviewSettingsCommand.ExecuteAsync(null);
            vm.ShowSectionCommand.Execute(SettingsSection.Appearance);
            await Fixture.PumpAsync();

            Find<RadioButton>(window, "ThemeDark").IsChecked = true;
            Find<RadioButton>(window, "MotionOn").IsChecked = true;
            await Fixture.PumpAsync(20);

            Assert.Equal(ThemeVariant.Dark, app.ActualThemeVariant);
            Assert.True(App.ReducedMotionPreference);
            Capture(window, "11-settings-appearance-dark.png");

            // The theme changes only here: Light applies at once too.
            Find<RadioButton>(window, "ThemeLight").IsChecked = true;
            await Fixture.PumpAsync();
            Assert.Equal(ThemeVariant.Light, app.ActualThemeVariant);
            Assert.Equal(ThemeChoice.Light, vm.Appearance.Theme);
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Light;
            App.ReducedMotionPreference = null;
        }
    }

    private static T Find<T>(Window window, string name)
        where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Capture(Window window, string name)
    {
        Directory.CreateDirectory(ScreensDirectory);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using WriteableBitmap? frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.True(frame.PixelSize.Width > 0 && frame.PixelSize.Height > 0);
        frame.Save(Path.Combine(ScreensDirectory, name), new PngBitmapEncoderOptions());
    }

    /// <summary>A shown main window with contoso/shop#42 open and analysed.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly string _settingsPath;

        public string SettingsPath => _settingsPath;

        private Session(MainWindow window, MainWindowViewModel viewModel, PullRequestViewModel pullRequest, FixtureReviewSource source, string settingsPath)
        {
            Source = source;
            Window = window;
            ViewModel = viewModel;
            PullRequest = pullRequest;
            _settingsPath = settingsPath;
        }

        public FixtureReviewSource Source { get; }

        public MainWindow Window { get; }

        public MainWindowViewModel ViewModel { get; }

        public PullRequestViewModel PullRequest { get; }

        public static async Task<Session> OpenAsync(AppSettings? settings = null)
        {
            string settingsPath = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");
            FixtureReviewSource source = Fixture.CreateSource();
            // The fixture's viewer is its author, who would land on Feedback: these tests read the change.
            settings ??= new AppSettings();
            settings.PullRequestModes.TryAdd(Fixture.Reference, nameof(ReviewMode.Review));
            MainWindowViewModel viewModel = new(source, settings, settingsPath);
            MainWindow window = new() { DataContext = viewModel };
            window.Show();

            await viewModel.OpenAsync(Fixture.Reference);
            PullRequestViewModel? pr = viewModel.PullRequest;
            Assert.NotNull(pr);
            await Fixture.WaitUntilAsync(() => !pr.IsAnalysing);
            Assert.Null(pr.Error);
            await Fixture.PumpAsync(10);
            return new Session(window, viewModel, pr, source, settingsPath);
        }

        public async Task PressAsync(PhysicalKey key)
        {
            Window.KeyPressQwerty(key, RawInputModifiers.None);
            Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            await Fixture.PumpAsync();
        }

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await PullRequest.DisposeAsync();
            try
            {
                File.Delete(_settingsPath);
            }
            catch (IOException)
            {
            }
        }
    }
}
