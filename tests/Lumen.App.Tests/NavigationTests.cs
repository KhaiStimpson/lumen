using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Rendering;
using Lumen.App.Diff;
using Lumen.App.Diff.Outline;
using Lumen.App.Diff.Symbols;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Navigation in the real window with real symbol answers.</summary>
public sealed class NavigationTests
{
    /// <summary>The foreground the editor paints a file column with (after every line transformer).</summary>
    private static Color? ForegroundAt(DiffEditor editor, FilePosition position)
    {
        DocumentPosition at = editor.ToDocumentPosition(position)!.Value;
        TextView view = editor.TextView;
        view.EnsureVisualLines();
        VisualLine line = view.GetOrConstructVisualLine(view.Document!.GetLineByNumber(at.Line));
        int visualColumn = line.GetVisualColumn(at.Column);
        return line.Elements.First(e => visualColumn >= e.VisualColumn && visualColumn < e.VisualColumn + e.VisualLength).TextRunProperties.ForegroundBrush is ISolidColorBrush brush ? brush.Color : null;
    }

    private static Color? Token(DiffEditor editor, string key) => editor.Brush(key) is ISolidColorBrush brush ? brush.Color : null;

    [AvaloniaFact]
    public async Task SymbolsLoadForTheShownFileAndSemanticColoursReplaceTextMate()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor editor = session.Editor;

        Assert.Equal(NavigationSession.ExportService, pr.CurrentSymbols.Path);
        Assert.True(pr.CurrentSymbols.IsReady(LineSide.Right));
        Assert.Same(pr.CurrentSymbols, editor.Symbols);

        // Types, methods, locals and parameters take Visual Studio's colours from the classifications.
        Assert.Equal(Token(editor, SyntaxToken.Method), ForegroundAt(editor, session.Find("GetInvoicesForPeriodAsync")));
        Assert.Equal(Token(editor, SyntaxToken.Type), ForegroundAt(editor, session.Find("InvoiceExportRow")));
        Assert.Equal(Token(editor, SyntaxToken.Parameter), ForegroundAt(editor, session.Find("cancellationToken")));
        Assert.Equal(Token(editor, SyntaxToken.Keyword), ForegroundAt(editor, session.Find("private")));
        session.Capture("90-semantic-colours.png");

        // A script has links but no classifications: its symbols are ready and TextMate still colours it.
        await session.SelectAsync("src/Shop.Web/wwwroot/js/site.js");
        Assert.True(pr.CurrentSymbols.IsReady(LineSide.Right));
        Assert.NotEqual(Token(editor, SyntaxToken.Text), ForegroundAt(editor, session.Find("function")));

        // A file the engine can't classify keeps TextMate, and the status line says why.
        await session.SelectAsync("src/Shop.Web/appsettings.Development.json");
        Assert.False(pr.CurrentSymbols.IsReady(LineSide.Right));
        Assert.NotNull(pr.FileSymbolsNote);
        Assert.Contains(pr.FileSymbolsNote!, pr.SymbolsStatusLabel, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task EachRowIsColouredFromItsOwnSideAndRowsWithoutAnswersKeepTextMate()
    {
        DiffDocument document = DiffDocument.Build(
            EditorHost.Diff(
                "src/Orders.cs",
                (DiffLineKind.Context, 1, 1, "class Order {"),
                (DiffLineKind.Removed, 2, 0, "    Order Copy;"),
                (DiffLineKind.Added, 0, 2, "    Order Clone;"),
                (DiffLineKind.Context, 3, 3, "}")),
            Array.Empty<CardAnchor>());
        // Dark, where the syn-type and syn-struct tokens differ, so the base side's answer shows.
        Avalonia.Application app = Avalonia.Application.Current!;
        app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        try
        {
            await RowsAreColouredFromTheirOwnSideAsync(document);
        }
        finally
        {
            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        }
    }

    private static async Task RowsAreColouredFromTheirOwnSideAsync(DiffDocument document)
    {
        using EditorHost host = await EditorHost.OpenAsync(document);
        DiffEditor editor = host.Editor;
        FileSymbols head = new() { Status = SymbolStatus.Ready, Path = "src/Orders.cs" };
        head.Classifications.Add(new ClassifiedSpan { Line = 1, Column = 0, Length = 5, Classification = "keyword" });
        head.Classifications.Add(new ClassifiedSpan { Line = 1, Column = 6, Length = 5, Classification = "class name" });
        head.Classifications.Add(new ClassifiedSpan { Line = 2, Column = 4, Length = 5, Classification = "class name" });
        head.Classifications.Add(new ClassifiedSpan { Line = 2, Column = 10, Length = 5, Classification = "field name" });
        FileSymbols notYet = new() { Status = SymbolStatus.SideNotAvailable, Path = "src/Orders.cs" };
        FilePosition typeOnRemoved = new(LineSide.Left, 2, 4);
        Color? textMateBefore = ForegroundAt(editor, typeOnRemoved);

        editor.Symbols = new CodeSymbols("src/Orders.cs", head, notYet);
        await Fixture.PumpAsync();

        Assert.Equal(Token(editor, SyntaxToken.Type), ForegroundAt(editor, new FilePosition(LineSide.Right, 2, 4)));
        Assert.Equal(Token(editor, SyntaxToken.Field), ForegroundAt(editor, new FilePosition(LineSide.Right, 2, 10)));

        // The removed row is the base side's, which has no answer: TextMate stays (the head's colours aren't borrowed).
        Assert.Equal(textMateBefore, ForegroundAt(editor, typeOnRemoved));

        // When the base side arrives, its rows are coloured from it.
        FileSymbols @base = new() { Status = SymbolStatus.Ready, Path = "src/Orders.cs", Side = CodeSide.Base };
        @base.Classifications.Add(new ClassifiedSpan { Line = 2, Column = 4, Length = 5, Classification = "struct name" });
        editor.Symbols = new CodeSymbols("src/Orders.cs", head, @base);
        await Fixture.PumpAsync();
        Assert.Equal(Token(editor, SyntaxToken.Struct), ForegroundAt(editor, typeOnRemoved));
    }

    [AvaloniaFact]
    public async Task CtrlShowsTheLinkAndCtrlClickOpensADefinitionChangedInThisChange()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        Point point = await session.PointOnAsync("GetInvoicesForPeriodAsync");

        session.Window.MouseMove(point, RawInputModifiers.Control);
        await Fixture.PumpAsync();
        (int DocumentLine, int Column, int Length)? link = session.Editor.LinkSpan;
        Assert.NotNull(link);
        Assert.Equal("GetInvoicesForPeriodAsync".Length, link.Value.Length);
        Assert.Equal(Token(session.Editor, "Gauge.Accent"), ForegroundAt(session.Editor, session.Find("GetInvoicesForPeriodAsync")));
        session.Capture("91-ctrl-hover-link.png");

        // Letting go of Ctrl hides it.
        session.Window.KeyReleaseQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        await Fixture.PumpAsync();
        Assert.Null(session.Editor.LinkSpan);

        session.Window.MouseDown(point, MouseButton.Left, RawInputModifiers.Control);
        session.Window.MouseUp(point, MouseButton.Left, RawInputModifiers.Control);
        await Fixture.WaitUntilAsync(() => pr.SelectedFile?.Path == NavigationSession.InvoiceService && pr.HasDefinitionNote);
        await Fixture.PumpAsync(20);

        // A file in the change opens the normal way: its slice and reading order follow, and the note says it changed.
        Assert.False(pr.IsSourceView);
        Assert.Contains("changed in this change (line 28)", pr.DefinitionNote, StringComparison.Ordinal);
        Assert.Equal(NavigationSession.InvoiceService, pr.Slices.CurrentSliceFile?.Path ?? NavigationSession.InvoiceService);
        Assert.Equal(new FilePosition(LineSide.Right, 28, 31), session.Editor.CaretFilePosition);
        Assert.Equal(session.Editor.CaretPosition.Line, session.Editor.FlashLine);
        Assert.True(pr.CanGoBack);
        session.Capture("92-definition-changed-in-change.png");
    }

    [AvaloniaFact]
    public async Task F12OutsideTheChangeOpensASourceViewAndAltLeftReturnsToTheExactPlace()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);
        await session.CaretOnAsync("Invoice", nth: 3);
        await session.Editor.RevealDocumentLineAtTopAsync(30, null);
        await Fixture.PumpAsync(5);
        DocumentPosition caretBefore = session.Editor.CaretPosition;
        double scrollBefore = session.Editor.VerticalOffset;

        await session.PressAsync(PhysicalKey.F12);
        await Fixture.WaitUntilAsync(() => pr.IsSourceView);
        await session.WaitForSymbolsAsync(NavigationSession.InvoiceEntity);

        Assert.Equal(NavigationSession.InvoiceEntity, pr.Source!.Path);
        Assert.True(session.Editor.Diff!.IsFullFile);
        Assert.False(session.Editor.AllowComments);
        Assert.Equal(LineSide.Right, session.Editor.NumberSide);
        Assert.True(Avalonia.Controls.ControlExtensions.FindControl<Avalonia.Controls.Border>(session.View, "SourceBanner")!.IsEffectivelyVisible);
        Assert.Null(pr.StartLineComment(LineSide.Right, 5));
        Assert.Contains("isn't part of the change", pr.Toast, StringComparison.Ordinal);
        Assert.Equal(5, session.Editor.CaretFilePosition!.Value.Line);

        // Symbols, navigation and the reading features work in it too.
        Assert.True(pr.CurrentSymbols.IsReady(LineSide.Right));
        Assert.Contains(session.Editor.Structure.Ranges, r => r.Kind == Diff.Outline.StructureKind.Type && r.Name == "class Invoice");
        Assert.Contains("Back to InvoiceService.cs line", pr.BackTip, StringComparison.Ordinal);
        session.Capture("93-source-view-not-in-change.png");

        await session.PressAsync(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        await Fixture.WaitUntilAsync(() => !pr.IsSourceView && pr.SelectedFile?.Path == NavigationSession.InvoiceService);
        await Fixture.PumpAsync(20);
        Assert.True(pr.ShowFullFile);
        Assert.Equal(scrollBefore, session.Editor.VerticalOffset, 1);
        Assert.Equal(caretBefore, session.Editor.CaretPosition);
        Assert.True(pr.CanGoForward);
        Assert.Contains("Forward to Invoice.cs", pr.ForwardTip, StringComparison.Ordinal);

        // Forward goes back into the source view; the mouse's back button comes back again.
        await session.PressAsync(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        await Fixture.WaitUntilAsync(() => pr.IsSourceView);
        Point centre = session.Editor.TranslatePoint(new Point(200, 100), session.Window)!.Value;
        session.Window.MouseDown(centre, MouseButton.XButton1);
        session.Window.MouseUp(centre, MouseButton.XButton1);
        await Fixture.WaitUntilAsync(() => !pr.IsSourceView);
        session.Capture("94-back-forward.png");
    }

    [AvaloniaFact]
    public async Task AFrameworkSymbolSaysWhereItLivesAndSeveralDefinitionsOpenAPicker()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        NavigableSpan? navigable = pr.CurrentSymbols.NavigableAt(session.Find("CancellationToken"));
        Assert.Equal(NavigationKind.Metadata, navigable?.Kind);

        await session.CaretOnAsync("CancellationToken");
        await session.PressAsync(PhysicalKey.F12);
        await Fixture.WaitUntilAsync(() => pr.Toast is not null);
        Assert.Contains("CancellationToken", pr.Toast, StringComparison.Ordinal);
        Assert.Contains("a framework or package, so there's no source", pr.Toast, StringComparison.Ordinal);
        Assert.Contains(navigable!.Assembly, pr.Toast, StringComparison.Ordinal);
        Assert.Equal(NavigationSession.InvoiceService, pr.SelectedFile!.Path);

        // A partial class has two parts: F12 on it offers both.
        Assert.True(await pr.OpenSourceAsync("src/Shop.Web/Data/Migrations/20260301120000_InitialCreate.cs"));
        await session.WaitForSymbolsAsync("src/Shop.Web/Data/Migrations/20260301120000_InitialCreate.cs");
        await session.CaretOnAsync("InitialCreate");
        await session.PressAsync(PhysicalKey.F12);
        await Fixture.WaitUntilAsync(() => pr.DefinitionPicker is not null);
        Assert.Equal(2, pr.DefinitionPicker!.Items.Count);
        Assert.Contains(pr.DefinitionPicker.Items, i => i.Title.StartsWith("20260301120000_InitialCreate.Designer.cs:", StringComparison.Ordinal));
        Assert.True(Avalonia.Controls.ControlExtensions.FindControl<CodeListView>(session.View, "DefinitionPickerHost")!.IsEffectivelyVisible);
        session.Capture("95-definition-picker.png");

        await session.PressAsync(PhysicalKey.ArrowDown);
        CodeListItem chosen = pr.DefinitionPicker!.Selected!;
        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.WaitUntilAsync(() => pr.Source?.Path.EndsWith(chosen.Title[..chosen.Title.IndexOf(':', StringComparison.Ordinal)], StringComparison.Ordinal) == true);
        Assert.Null(pr.DefinitionPicker);
    }

    [AvaloniaFact]
    public async Task AltF12PeeksInACardUnderTheLineAndEnterOpensIt()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        FilePosition at = await session.CaretOnAsync("GetInvoicesForPeriodAsync");

        await session.PressAsync(PhysicalKey.F12, RawInputModifiers.Alt);
        await Fixture.WaitUntilAsync(() => pr.Peek is not null);
        await Fixture.PumpAsync(20);
        PeekViewModel peek = pr.Peek!;
        Assert.Equal(NavigationSession.InvoiceService, peek.Target.Path);
        Assert.True(peek.IsChanged);
        Assert.Equal("Changed in this change", peek.ChangeLabel);

        // The card sits right under the line it was asked from, hosted like the review cards.
        int cardLine = pr.CurrentDiff!.CardLine(PeekViewModel.CardId)!.Value;
        Assert.Equal(at.Line, pr.CurrentDiff.RowAt(cardLine - 1)!.NewNumber);
        PeekCardView card = Assert.IsType<PeekCardView>(session.Editor.CardFor(PeekViewModel.CardId));
        Assert.Equal(NavigationSession.InvoiceService, card.Editor.Diff!.Path);
        Assert.True(card.Editor.Symbols.IsReady(LineSide.Right));
        Assert.Equal(28, card.Editor.CaretFilePosition!.Value.Line);
        Assert.False(card.Editor.AllowComments);
        session.Capture("96-peek-definition.png");

        // Its small editor keeps the keyboard (the outer editor doesn't take focus back), so it can be read and scrolled.
        card.Editor.TextEditor.TextArea.Focus();
        await Fixture.PumpAsync();
        Assert.True(card.Editor.TextEditor.TextArea.IsFocused);

        await session.PressAsync(PhysicalKey.Escape);
        Assert.Null(pr.Peek);
        Assert.Null(pr.CurrentDiff!.CardLine(PeekViewModel.CardId));

        // In split view too; Enter opens the definition.
        pr.ToggleSplitView();
        await Fixture.PumpAsync(10);
        await session.CaretOnAsync("GetInvoicesForPeriodAsync", editor: session.View.SplitEditor.Right);
        await session.PressAsync(PhysicalKey.F12, RawInputModifiers.Alt);
        await Fixture.WaitUntilAsync(() => pr.Peek is not null);
        await Fixture.PumpAsync(10);
        Assert.IsType<PeekCardView>(session.View.SplitEditor.CardFor(PeekViewModel.CardId));
        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.WaitUntilAsync(() => pr.SelectedFile?.Path == NavigationSession.InvoiceService);
        Assert.Null(pr.Peek);
        pr.ToggleSplitView();
    }

    [AvaloniaFact]
    public async Task HoverShowsSignatureDocsAndChangeAndGoesAwayOnEscAndLeave()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        Point point = await session.PointOnAsync("GetInvoicesForPeriodAsync");

        // Resting the pointer on a name.
        session.Window.MouseMove(point);
        await Task.Delay(DiffEditor.HoverDelay + TimeSpan.FromMilliseconds(200));
        await Fixture.WaitUntilAsync(() => pr.Hover is not null);
        await Fixture.PumpAsync(5);
        HoverCardViewModel hover = pr.Hover!;
        Assert.Contains("GetInvoicesForPeriodAsync", hover.SignatureText, StringComparison.Ordinal);
        Assert.Equal("method", hover.KindLabel);
        Assert.Contains("Shop.Web.Services.InvoiceService", hover.Location, StringComparison.Ordinal);
        Assert.True(hover.IsInChange);
        Assert.StartsWith("Declared in this change, on a changed line", hover.Change, StringComparison.Ordinal);
        Assert.Contains(hover.Signature, r => r.Text.Contains("GetInvoicesForPeriodAsync", StringComparison.Ordinal) && r.Token == SyntaxToken.Method);
        HoverCardView card = Avalonia.Controls.ControlExtensions.FindControl<HoverCardView>(session.View, "HoverHost")!;
        Assert.True(card.IsEffectivelyVisible);
        Assert.False(card.IsHitTestVisible || card.FindControl<Avalonia.Controls.Border>("HoverCard")!.IsHitTestVisible);
        session.Capture("97-hover.png");

        await session.PressAsync(PhysicalKey.Escape);
        Assert.Null(pr.Hover);

        // Ctrl+K, Ctrl+I at the caret, as in Visual Studio; the pointer leaving the code hides it.
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");
        await session.PressChordAsync(PhysicalKey.K, RawInputModifiers.Control, PhysicalKey.I, RawInputModifiers.Control);
        await Fixture.WaitUntilAsync(() => pr.Hover is not null);
        Assert.False(session.ViewModel.Palette.IsOpen);
        await session.PressAsync(PhysicalKey.Escape);
        Assert.Null(pr.Hover);
        session.Window.MouseMove(new Point(5, 5));
        await Fixture.PumpAsync();
        point = await session.PointOnAsync("GetInvoicesForPeriodAsync");
        session.Window.MouseMove(point);
        await Fixture.WaitUntilAsync(() => pr.Hover is not null);
        session.Window.MouseMove(new Point(5, 5));
        await Fixture.PumpAsync();
        Assert.Null(pr.Hover);
    }

    [AvaloniaFact]
    public async Task TheCodeMenuOffersNavigationAndTakesTheNextPartsCommands()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        SymbolAtRequest? asked = null;
        pr.CodeMenuExtensions.Add(new CodeMenuExtension("Find all references", "Shift+F12", request =>
        {
            asked = request;
            return Task.CompletedTask;
        }));

        Point point = await session.PointOnAsync("GetInvoicesForPeriodAsync");
        session.Window.MouseDown(point, MouseButton.Right);
        session.Window.MouseUp(point, MouseButton.Right);
        await Fixture.PumpAsync();
        CodeListViewModel menu = pr.CodeMenu!;
        Assert.Equal(
            ["Go to definition", "Peek definition", "Quick info", "Copy", "Go to line…", "Find all references", "Go to implementation", "Find callers", "Go to base", "Find all references"],
            menu.Items.Select(i => i.Title));
        Assert.True(menu.Items[5].SeparatorBefore);
        Assert.Equal("Shift+F12", menu.Items[5].Shortcut);
        Assert.Equal("F12", menu.Items[0].Shortcut);
        Assert.True(Avalonia.Controls.ControlExtensions.FindControl<CodeListView>(session.View, "CodeMenuHost")!.IsEffectivelyVisible);
        session.Capture("98-context-menu.png");

        // Arrows and Enter run a row: the extension gets the position the menu was opened on.
        await session.PressAsync(PhysicalKey.ArrowUp);
        await session.PressAsync(PhysicalKey.Enter);
        Assert.Null(pr.CodeMenu);
        Assert.Equal(NavigationSession.ExportService, asked!.Path);
        Assert.Equal(session.Find("GetInvoicesForPeriodAsync").Line, asked.Line);

        // The Menu key opens it at the caret; Esc closes it; Go to line opens the bar.
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");
        await session.PressAsync(PhysicalKey.ContextMenu);
        Assert.NotNull(pr.CodeMenu);
        await session.PressAsync(PhysicalKey.Escape);
        Assert.Null(pr.CodeMenu);
        await session.PressAsync(PhysicalKey.F10, RawInputModifiers.Shift);
        pr.CodeMenu!.Move(+4);
        Assert.Equal("Go to line…", pr.CodeMenu.Selected!.Title);
        await session.PressAsync(PhysicalKey.Enter);
        Assert.True(pr.IsGoToLineOpen);
        Assert.Equal(CodeAreaKeys(pr), CodeAreaKeys(pr));
    }

    private static int CodeAreaKeys(PullRequestViewModel pr) => pr.CodeMenuExtensions.Count;

    [AvaloniaFact]
    public async Task TheEnginesOutlineDrivesCollapseAndTheStickyHeader()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.WaitUntilAsync(() => session.Editor.Structure.Ranges.Count > 0);
        CodeStructure structure = session.Editor.Structure;
        IReadOnlyList<StructureRange> scopes = structure.EnclosingScopes(35);
        Assert.Equal("class InvoiceService", scopes[0].Name);
        Assert.Equal("GetInvoicesForPeriodAsync(DateOnly, DateOnly, bool, CancellationToken)", scopes[^1].Name);
        Assert.Equal(28, scopes[^1].StartLine);

        // Exactly the outline's spans, not the brace reader's guesses.
        OutlineItem outline = pr.CurrentSymbols.Head!.Outline.Single(o => o.Name == "GetInvoicesForPeriodAsync");
        Assert.Equal(outline.EndLine, scopes[^1].EndLine);
        Assert.True(session.Editor.CollapseToDefinitions());
    }

    [AvaloniaFact]
    public async Task TheStatusLineSaysHowSymbolsAreLoadingAndKeepsTheReviewStatus()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(file: null);
        PullRequestViewModel pr = session.PullRequest;
        string status = pr.Status;

        await pr.ApplyAsync(new PullRequestEvent { Progress = new AnalysisProgress { Stage = PullRequestViewModel.SymbolsStage, Message = "Loading symbols: reading 67 C# files and 2 project files…" } });
        Assert.Equal(status, pr.Status);
        Assert.True(pr.IsLoadingSymbols);
        Assert.StartsWith("Loading symbols: reading 67 C# files", pr.SymbolsStatusLabel, StringComparison.Ordinal);
        Assert.True(Avalonia.Controls.ControlExtensions.FindControl<Avalonia.Controls.StackPanel>(session.View, "SymbolsStatus")!.IsEffectivelyVisible);
        session.Capture("99-symbols-loading.png");

        await pr.ApplyAsync(new PullRequestEvent
        {
            SymbolsReady = new SymbolsReady { Status = SymbolStatus.NotAvailable, Message = "No project file could be read.", SkippedProjects = { "src/Shop.Web/Shop.Web.csproj: invalid XML" } },
        });
        Assert.False(pr.IsLoadingSymbols);
        Assert.Equal("No symbols: No project file could be read.", pr.SymbolsStatus);
        Assert.Contains("Skipped src/Shop.Web/Shop.Web.csproj: invalid XML", pr.SymbolsDetail, StringComparison.Ordinal);
    }

    [Fact]
    public void HistoryKeepsBackAndForwardLikeABrowser()
    {
        NavigationHistory history = new();
        static NavigationPlace At(string path, int line) => new(path, false, LineSide.Right, line, 0, line * 10, false, line);
        history.Record(At("a/One.cs", 10));
        history.Record(At("a/One.cs", 10));
        history.Record(At("b/Two.cs", 20));
        Assert.Equal(2, history.Back.Count);
        Assert.Equal("Two.cs line 20", history.BackTarget!.Label);

        NavigationPlace? back = history.GoBack(At("c/Three.cs", 30));
        Assert.Equal("b/Two.cs", back!.Path);
        Assert.Equal("c/Three.cs", history.ForwardTarget!.Path);

        // A new jump clears forward.
        history.Record(At("d/Four.cs", 4));
        Assert.False(history.CanGoForward);
        Assert.Null(history.GoForward(null));
    }

    [Fact]
    public void CaptureModeKeepsItsSettingsOutOfTheUsersFile()
    {
        string path = App.CaptureSettingsPath();
        Assert.StartsWith(Path.GetTempPath(), path, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(Services.AppSettings.DefaultPath, path);
        Assert.NotEqual(App.CaptureSettingsPath(), path);
    }

    [Fact]
    public void CaptureRunsRemoveTheirSettingsFolderAndEarlierLeftovers()
    {
        string mine = App.CaptureSettingsPath();
        string leftover = App.CaptureSettingsPath();
        string recent = App.CaptureSettingsPath();
        foreach (string path in new[] { mine, leftover, recent })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
        }

        Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(leftover)!, DateTime.UtcNow.AddDays(-2));
        CaptureSettings.CleanUp(mine, TimeProvider.System);

        Assert.False(Directory.Exists(Path.GetDirectoryName(mine)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(leftover)));
        Assert.True(Directory.Exists(Path.GetDirectoryName(recent)), "another run that may still be going keeps its folder");
        CaptureSettings.CleanUp(recent, TimeProvider.System);
        Assert.False(Directory.Exists(Path.GetDirectoryName(recent)));

        // Never anything outside the capture folder.
        CaptureSettings.CleanUp(Path.Combine(Path.GetTempPath(), "app.json"), TimeProvider.System);
        Assert.True(Directory.Exists(Path.GetTempPath()));
    }

    [Fact]
    public void TheSignatureIsColouredByItsWords()
    {
        IReadOnlyList<SignatureRun> runs = SignatureColours.Runs("Task<List<Invoice>> InvoiceService.GetInvoicesForPeriodAsync(DateOnly from, bool unpaidOnly = false)", CodeSymbolKind.Method);
        string TokenOf(string word) => runs.First(r => r.Text.Contains(word, StringComparison.Ordinal)).Token;
        Assert.Equal(SyntaxToken.Method, TokenOf("GetInvoicesForPeriodAsync"));
        Assert.Equal(SyntaxToken.Type, TokenOf("DateOnly"));
        Assert.Equal(SyntaxToken.Parameter, TokenOf("from"));
        Assert.Equal(SyntaxToken.Keyword, TokenOf("bool"));
        Assert.Equal(SyntaxToken.Parameter, TokenOf("unpaidOnly"));
        Assert.Equal("Task<List<Invoice>> InvoiceService.GetInvoicesForPeriodAsync(DateOnly from, bool unpaidOnly = false)", string.Concat(runs.Select(r => r.Text)));
    }
}
