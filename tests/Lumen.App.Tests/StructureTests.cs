using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Lumen.App.Diff;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Go to symbol, the file outline and member lenses in the real window.</summary>
public sealed class StructureTests
{
    [AvaloniaFact]
    public async Task CtrlTSearchesSymbolsInThePaletteAndEnterGoesThere()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync();
        CommandPaletteViewModel palette = session.ViewModel.Palette;

        await session.PressAsync(PhysicalKey.T, RawInputModifiers.Control);
        Assert.True(palette.IsOpen);
        Assert.True(palette.IsSymbolMode);
        Assert.StartsWith("Symbols in this review", palette.Hint, StringComparison.Ordinal);

        // Typing is debounced; a newer query cancels the older one.
        palette.Query = "@Invo";
        Task first = palette.SymbolSearchTask;
        palette.Query = "@GIFP";
        await first;
        await palette.SymbolSearchTask;
        await Fixture.PumpAsync(5);

        PaletteItemViewModel hit = palette.Items.First();
        Assert.Equal(PaletteItemKind.Symbol, hit.Kind);
        Assert.StartsWith("GetInvoicesForPeriodAsync", hit.Title, StringComparison.Ordinal);
        Assert.Equal("method", hit.KindLabel);
        Assert.Contains("InvoiceService", hit.Detail, StringComparison.Ordinal);
        Assert.Contains("InvoiceService.cs:", hit.Detail, StringComparison.Ordinal);
        Assert.Equal("changed in this change", hit.Tag);
        session.Capture("B1-go-to-symbol.png");

        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.WaitUntilAsync(() => session.PullRequest.ShownPath == NavigationSession.InvoiceService);
        Assert.False(palette.IsOpen);
        Assert.True(session.PullRequest.CanGoBack);

        // Without the prefix the palette is files and actions again.
        palette.Query = "Invoice";
        Assert.False(palette.IsSymbolMode);
        Assert.Null(palette.SymbolNote);
    }

    [AvaloniaFact]
    public async Task CtrlF2OpensTheOutlineFiltersItAndFollowsTheReader()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);

        // The header's outline button names the member the reader is in.
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");
        await Fixture.WaitUntilAsync(() => pr.CurrentMember?.Name == "GetInvoicesForPeriodAsync");
        Assert.Equal("InvoiceService › GetInvoicesForPeriodAsync", pr.CurrentMemberLabel);

        await session.PressAsync(PhysicalKey.F2, RawInputModifiers.Control);
        FileOutlineViewModel outline = pr.Outline!;
        Assert.True(session.View.FindControl<OutlineView>("OutlineHost")!.IsEffectivelyVisible);
        Assert.Equal("InvoiceService", outline.Items[0].Name);
        Assert.Contains(outline.Items, i => i.IsChanged && i.Name == "GetInvoicesForPeriodAsync");
        Assert.Single(outline.Items, i => i.IsCurrent);
        Assert.Equal("GetInvoicesForPeriodAsync", outline.Selected!.Name);
        await Fixture.WaitUntilAsync(() => session.View.FindControl<OutlineView>("OutlineHost")!.FindControl<TextBox>("OutlineFilter")!.IsFocused);
        session.Capture("B2-file-outline.png");

        // Typing filters; arrows and Enter go.
        session.Window.KeyTextInput("Get");
        await Fixture.PumpAsync();
        Assert.Equal("Get", outline.Filter);
        Assert.All(outline.Items, i => Assert.Contains("Get", i.Detail, StringComparison.OrdinalIgnoreCase));
        outline.Filter = "Invoice";
        Assert.All(outline.Items, i => Assert.True(i.Name.Contains("Invoice", StringComparison.OrdinalIgnoreCase) || i.Detail.Contains("Invoice", StringComparison.OrdinalIgnoreCase)));
        outline.Filter = "";
        await session.PressAsync(PhysicalKey.ArrowUp);
        OutlineEntryViewModel target = outline.Selected!;
        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.PumpAsync(20);
        Assert.Null(pr.Outline);
        Assert.Equal(target.Item.Line, session.Editor.CaretFilePosition!.Value.Line);

        // Esc closes it.
        pr.OpenOutline();
        Assert.NotNull(pr.Outline);
        await session.PressAsync(PhysicalKey.Escape);
        Assert.Null(pr.Outline);
    }

    [AvaloniaFact]
    public async Task ScriptsViewsAndStylesheetsHaveOutlinesToo()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync("src/Shop.Web/wwwroot/js/pages/orders-edit.js");
        PullRequestViewModel pr = session.PullRequest;
        pr.OpenOutline();
        Assert.NotNull(pr.Outline);
        Assert.Contains(pr.Outline!.All, i => i.Name == "showErrors");
        await session.SelectAsync("src/Shop.Web/wwwroot/css/site.css");
        pr.OpenOutline();
        Assert.NotEmpty(pr.Outline!.All);
        await session.SelectAsync("src/Shop.Web/Pages/Orders/Edit.cshtml");
        pr.OpenOutline();
        Assert.NotNull(pr.Outline);

        // Views, scripts and stylesheets have no lenses (the engine counts C# members): no rows are reserved for them.
        await Fixture.PumpAsync(10);
        Assert.Empty(pr.Lenses);
        Assert.DoesNotContain(session.Editor.Diff!.Rows, r => r.CardId?.StartsWith(MemberLensViewModel.CardPrefix, StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task LensesStandAboveChangedMembersWithCountsAndOpenTheReferences()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor editor = session.Editor;
        await Fixture.WaitUntilAsync(() => pr.Lenses.Count > 0 && pr.Lenses.All(l => l.IsLoaded), TimeSpan.FromSeconds(30));
        await Fixture.PumpAsync(10);

        MemberLensViewModel lens = pr.Lenses.Single(l => l.Member.Name == "GetInvoicesForPeriodAsync");
        Assert.Matches(@"^\d+ references?, \d+ outside this change$", lens.Text);

        // The lens row sits directly above the declaration's line (or the first of its lines the diff shows).
        int lensLine = editor.Diff!.CardLine(lens.Id)!.Value;
        Assert.Equal(DiffRowKind.Card, editor.Diff.RowAt(lensLine)!.Kind);
        Assert.True(editor.Diff.RowAt(lensLine + 1)!.NewNumber >= lens.Member.Line);
        Assert.IsType<LensView>(editor.CardFor(lens.Id));
        session.Capture("B3-member-lenses.png");

        // Clicking it lists the member's references.
        await lens.OpenAsync();
        Assert.NotNull(pr.References);
        Assert.Contains("GetInvoicesForPeriodAsync", pr.References!.Symbol, StringComparison.Ordinal);
        pr.CloseReferencesPanel();

        // Alt+2 with the caret in the member does the same.
        await session.CaretOnAsync("GetInvoicesForPeriodAsync");
        await Fixture.WaitUntilAsync(() => pr.CurrentMember?.Name == "GetInvoicesForPeriodAsync");
        await session.PressAsync(PhysicalKey.Digit2, RawInputModifiers.Alt);
        await Fixture.WaitUntilAsync(() => pr.References is { IsSearching: false });
        pr.CloseReferencesPanel();

        // Split view keeps them on the head side; the full file keeps them too.
        pr.ToggleSplitView();
        await Fixture.PumpAsync(20);
        Assert.NotNull(session.View.SplitEditor.Right.Diff!.CardLine(lens.Id));
        Assert.Null(session.View.SplitEditor.Left.Diff!.CardLine(lens.Id));
        pr.ToggleSplitView();
        pr.ShowFullFile = true;
        await Fixture.PumpAsync(20);
        Assert.NotNull(editor.Diff!.CardLine(lens.Id));
        MemberLensViewModel classLens = pr.Lenses.Single(l => l.Member.Name == "InvoiceService");
        Assert.False(classLens.IsDisplaced);
        Assert.Equal(0, classLens.IndentColumns);
        Assert.Equal(4, lens.IndentColumns);
        Assert.Equal(0, ((LensView)editor.CardFor(classLens.Id)!).FindControl<StackPanel>("LensLine")!.Margin.Left);

        // The preference turns them off (and back on).
        CodeAreaSettings.Current.MemberLenses = false;
        try
        {
            await Fixture.PumpAsync(10);
            FieldInfo? field = typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).GetField("PropertyChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            IEnumerable<string> handlers = (field?.GetValue(CodeAreaSettings.Current) as Delegate)?.GetInvocationList().Select(d => d.Target?.GetType().Name + "." + d.Method.Name) ?? [];
            Assert.True(pr.CurrentDiff!.CardLine(lens.Id) is null, string.Join(", ", handlers) + " setting: " + CodeAreaSettings.Current.MemberLenses + " cards: " + string.Join(";", pr.CurrentDiff!.Rows.Where(r => r.CardId is not null).Select(r => r.CardId)) + " lens: " + lens.Id + " source: " + pr.IsSourceView + " file: " + pr.SelectedFile?.Path);
            Assert.Null(editor.Diff!.CardLine(lens.Id));
        }
        finally
        {
            CodeAreaSettings.Current.MemberLenses = true;
        }

        await Fixture.PumpAsync(10);
        Assert.NotNull(editor.Diff!.CardLine(lens.Id));
    }

    [AvaloniaFact]
    public async Task ArrivingLensesKeepTheLineAtTheTopWhereItWas()
    {
        await using NavigationSession session = await NavigationSession.OpenAsync(NavigationSession.InvoiceService);
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor editor = session.Editor;
        pr.ShowFullFile = true;
        await Fixture.WaitUntilAsync(() => pr.Lenses.Count > 0);
        await Fixture.PumpAsync(10);
        CodeAreaSettings.Current.MemberLenses = false;
        try
        {
            await Fixture.PumpAsync(10);
            MemberLensViewModel lens = pr.Lenses[0];
            await editor.RevealDocumentLineAtTopAsync(editor.Diff!.DocumentLineForNewLine(lens.Member.Line + 2)!.Value, null);
            await Fixture.PumpAsync(10);
            int watched = lens.Member.Line + 2;
            double ScreenY() => editor.TextView.GetVisualTopByDocumentLine(editor.Diff!.DocumentLineForNewLine(watched)!.Value) - editor.VerticalOffset;
            double before = ScreenY();

            CodeAreaSettings.Current.MemberLenses = true;
            await Fixture.WaitUntilAsync(() => editor.Diff!.CardLine(lens.Id) is not null);
            await Fixture.PumpAsync(20);

            // The lens row went in above the reader's top line; that line hasn't moved on screen.
            Assert.True(editor.Diff!.CardLine(lens.Id) < editor.Diff.DocumentLineForNewLine(watched));
            Assert.True(Math.Abs(before - ScreenY()) < 2, $"before {before} after {ScreenY()} offset {editor.VerticalOffset} top {editor.TopDocumentLine} lens {editor.Diff.CardLine(lens.Id)} watched {editor.Diff.DocumentLineForNewLine(watched)} lenses {string.Join(",", pr.Lenses.Select(l => l.Member.Line))}");
        }
        finally
        {
            CodeAreaSettings.Current.MemberLenses = true;
        }
    }

    [AvaloniaFact]
    public void LensesInADiffDocumentStandAboveTheirLineInBothViews()
    {
        DiffDocument document = DiffDocument.Build(
            EditorHost.Diff(
                "src/Orders.cs",
                (DiffLineKind.Context, 1, 1, "class Order {"),
                (DiffLineKind.Removed, 2, 0, "    void Save(int a)"),
                (DiffLineKind.Added, 0, 2, "    void Save(int a, int b)"),
                (DiffLineKind.Context, 3, 3, "}")),
            [new CardAnchor("lens:x", LineSide.Right, 2) { Before = true }]);
        int line = document.CardLine("lens:x")!.Value;
        Assert.Equal(DiffRowKind.Removed, document.RowAt(line - 1)!.Kind);
        Assert.Equal(2, document.RowAt(line + 1)!.NewNumber);

        SplitDocument split = document.Split();
        int lensLine = split.Right.CardLine("lens:x")!.Value;
        Assert.Equal(2, split.Right.RowAt(lensLine + 1)!.NewNumber);
        Assert.Equal("spacer:lens:x", split.Left.RowAt(lensLine)!.CardId);
    }
}
