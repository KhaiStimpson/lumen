using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>
/// The real window on the razor-pages-app-pr fixture with real symbol answers (<see cref="SymbolReviewSource"/>), for
/// the navigation tests.
/// </summary>
internal sealed class NavigationSession : IAsyncDisposable
{
    public const string ExportService = "src/Shop.Web/Services/InvoiceExportService.cs";
    public const string InvoiceService = "src/Shop.Web/Services/InvoiceService.cs";
    public const string InvoiceEntity = "src/Shop.Web/Data/Entities/Invoice.cs";

    private readonly string _settingsPath;

    private NavigationSession(MainWindow window, MainWindowViewModel viewModel, SymbolReviewSource source, string settingsPath)
    {
        Window = window;
        ViewModel = viewModel;
        Source = source;
        _settingsPath = settingsPath;
    }

    public static string FixtureDirectory => Path.Combine(AppContext.BaseDirectory, "fixtures", "razor-pages-app-pr");

    public MainWindow Window { get; }

    public MainWindowViewModel ViewModel { get; }

    public SymbolReviewSource Source { get; }

    public PullRequestViewModel PullRequest => ViewModel.PullRequest!;

    public PullRequestView View => Window.GetVisualDescendants().OfType<PullRequestView>().First();

    public DiffEditor Editor => View.Editor;

    /// <param name="withBase">The base side answers too (removed lines have symbols).</param>
    /// <param name="width">The window's width (1280 for the narrow layouts).</param>
    /// <param name="headDirectory">The head's code for the symbols, in place of the fixture's (a copy a test edited).</param>
    public static async Task<NavigationSession> OpenAsync(string? file = ExportService, bool withBase = false, double width = 1400, string? headDirectory = null)
    {
        string settingsPath = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");
        SymbolReviewSource source = await SymbolReviewSource.CreateForFixtureAsync(FixtureDirectory, withBase, headDirectory);
        // The fixture's viewer is its author, who would land on Feedback: these tests read the change.
        AppSettings settings = new();
        settings.PullRequestModes["contoso/shop#42"] = nameof(ReviewMode.Review);
        MainWindowViewModel viewModel = new(source, settings, settingsPath);
        MainWindow window = new() { DataContext = viewModel, Width = width, Height = 900 };
        window.Show();
        await viewModel.OpenAsync("contoso/shop#42");
        PullRequestViewModel pr = viewModel.PullRequest!;
        await Fixture.WaitUntilAsync(() => !pr.IsAnalysing);
        Assert.Null(pr.Error);
        NavigationSession session = new(window, viewModel, source, settingsPath);
        if (file is not null)
        {
            await session.SelectAsync(file);
        }

        return session;
    }

    /// <summary>Shows a changed file and waits for its head symbols.</summary>
    public async Task SelectAsync(string path)
    {
        PullRequestViewModel pr = PullRequest;
        pr.ShowTab(PullRequestTab.Files);
        await pr.SelectFileAsync(pr.Files.Single(f => f.Path == path));
        await WaitForSymbolsAsync(path);
    }

    public async Task WaitForSymbolsAsync(string path)
    {
        await Fixture.WaitUntilAsync(() => PullRequest.CurrentSymbols.Path == path && (PullRequest.CurrentSymbols.IsReady(LineSide.Right) || PullRequest.FileSymbolsNote is not null), TimeSpan.FromSeconds(60));
        await Fixture.PumpAsync(10);
    }

    /// <summary>The file position of a name's <paramref name="nth"/> whole-word use in the shown document (inside the name).</summary>
    public FilePosition Find(string word, int nth = 1, DiffEditor? editor = null)
    {
        editor ??= Editor;
        FindMatch match = OccurrenceHighlighter.Find(editor.Diff!, word).Skip(nth - 1).First();
        return editor.ToFilePosition(new DocumentPosition(match.DocumentLine, match.Column + 1))!.Value;
    }

    /// <summary>Puts the caret on a name and scrolls it into view.</summary>
    public async Task<FilePosition> CaretOnAsync(string word, int nth = 1, DiffEditor? editor = null)
    {
        editor ??= Editor;
        FilePosition position = Find(word, nth, editor);
        DocumentPosition at = editor.ToDocumentPosition(position)!.Value;
        editor.TextEditor.TextArea.Focus();
        editor.PlaceCaret(at);
        await editor.RevealDocumentLineAsync(at.Line, null);
        await Fixture.PumpAsync(5);
        return position;
    }

    /// <summary>The window point at the middle of a name, after scrolling it into view.</summary>
    public async Task<Point> PointOnAsync(string word, int nth = 1)
    {
        FilePosition position = Find(word, nth);
        DocumentPosition at = Editor.ToDocumentPosition(position)!.Value;
        await Editor.RevealDocumentLineAsync(at.Line, null);
        await Fixture.PumpAsync(5);
        Rect rect = Editor.TokenRect(at.Line, at.Column, 1);
        return Editor.TranslatePoint(rect.Center, Window)!.Value;
    }

    /// <summary>The named control in the window (it must exist).</summary>
    public T Find<T>(string name)
        where T : Avalonia.Controls.Control =>
        Window.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException($"No {typeof(T).Name} named {name}.");

    /// <summary>A real click in the middle of <paramref name="control"/>.</summary>
    public async Task ClickAsync(Avalonia.Controls.Control control)
    {
        Point centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)!.Value;
        Window.MouseDown(centre, MouseButton.Left);
        Window.MouseUp(centre, MouseButton.Left);
        await Fixture.PumpAsync();
    }

    public async Task PressAsync(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(key, modifiers);
        Window.KeyReleaseQwerty(key, modifiers);
        await Fixture.PumpAsync();
    }

    /// <summary>
    /// A two-key chord (Ctrl+M, O). The second key has to come within the chord's two seconds, so only queued work
    /// runs between the keys, not timed frames: on a slow machine those can take longer than the chord lasts.
    /// </summary>
    public async Task PressChordAsync(PhysicalKey first, RawInputModifiers firstModifiers, PhysicalKey second, RawInputModifiers secondModifiers = RawInputModifiers.None)
    {
        Window.KeyPressQwerty(first, firstModifiers);
        Window.KeyReleaseQwerty(first, firstModifiers);
        Fixture.RunQueuedWork();
        Window.KeyPressQwerty(second, secondModifiers);
        Window.KeyReleaseQwerty(second, secondModifiers);
        await Fixture.PumpAsync();
    }

    public void Capture(string name)
    {
        Directory.CreateDirectory(AppSession.ScreensDirectory);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using WriteableBitmap? frame = Window.CaptureRenderedFrame();
        frame!.Save(Path.Combine(AppSession.ScreensDirectory, name), new PngBitmapEncoderOptions());
    }

    public async ValueTask DisposeAsync()
    {
        Window.Close();
        await PullRequest.DisposeAsync();
        await Source.DisposeAsync();
        try
        {
            File.Delete(_settingsPath);
        }
        catch (IOException)
        {
        }
    }
}
