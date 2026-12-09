using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;

namespace Lumen.App.Tests;

/// <summary>Reading comfort in the real window, through Visual Studio's keys.</summary>
public sealed class CodeAreaKeysTests
{
    private const string Service = "LegacyCsvImporter.cs";

    private static async Task<AppSession> OpenOnServiceAsync(AppSettings? settings = null)
    {
        AppSession session = await AppSession.OpenAsync(settings: settings);
        PullRequestViewModel pr = session.PullRequest;
        await pr.SelectFileAsync(pr.Files.Single(f => f.Path.EndsWith(Service, StringComparison.Ordinal)));
        await Fixture.PumpAsync(10);
        return session;
    }

    [AvaloniaFact]
    public async Task CtrlPlusMinusZeroAndCtrlWheelZoomAndTheZoomIsRemembered()
    {
        await using AppSession session = await OpenOnServiceAsync();
        DiffEditor editor = session.Find<DiffEditor>("Editor");
        try
        {
            await session.PressAsync(PhysicalKey.Equal, RawInputModifiers.Control);
            Assert.Equal(110, CodeAreaSettings.Current.Zoom);
            Assert.Equal(13.2, editor.CodeFontSize, 1);
            Assert.True(session.Find<Border>("ZoomBadge").IsVisible);
            Assert.Equal("Zoom 110%", session.Find<TextBlock>("ZoomBadgeText").Text);
            Assert.Equal(110, AppSettings.Load(session.SettingsPath).CodeZoom);

            // Ctrl+wheel over the code, as in Visual Studio.
            Point centre = editor.TranslatePoint(new Point(editor.Bounds.Width / 2, editor.Bounds.Height / 2), session.Window)!.Value;
            session.Window.MouseWheel(centre, new Vector(0, 1), RawInputModifiers.Control);
            await Fixture.PumpAsync();
            Assert.Equal(125, CodeAreaSettings.Current.Zoom);
            session.Capture("70-zoom-125.png");

            await session.PressAsync(PhysicalKey.Minus, RawInputModifiers.Control);
            await session.PressAsync(PhysicalKey.Minus, RawInputModifiers.Control);
            await session.PressAsync(PhysicalKey.Minus, RawInputModifiers.Control);
            Assert.Equal(90, CodeAreaSettings.Current.Zoom);

            await session.PressAsync(PhysicalKey.Digit0, RawInputModifiers.Control);
            Assert.Equal(100, CodeAreaSettings.Current.Zoom);
            Assert.Equal(100, AppSettings.Load(session.SettingsPath).CodeZoom);
        }
        finally
        {
            CodeAreaSettings.Current.ResetZoom();
        }

        // A saved zoom is where the next start begins; Settings can set and reset it.
        await using AppSession again = await OpenOnServiceAsync(new AppSettings { CodeZoom = 150 });
        try
        {
            Assert.Equal(150, CodeAreaSettings.Current.Zoom);
            Assert.Equal(18, again.Find<DiffEditor>("Editor").CodeFontSize, 1);
            again.ViewModel.Appearance.CodeZoom = 200;
            Assert.Equal(200, CodeAreaSettings.Current.Zoom);
            again.ViewModel.Appearance.ResetZoomCommand.Execute(null);
            Assert.Equal(100, AppSettings.Load(again.SettingsPath).CodeZoom);

            again.ViewModel.Appearance.TabSize = 8;
            Assert.Equal(8, CodeAreaSettings.Current.TabSize);
            Assert.Equal(8, AppSettings.Load(again.SettingsPath).TabSize);
        }
        finally
        {
            CodeAreaSettings.Current.ResetZoom();
            CodeAreaSettings.Current.TabSize = CodeAreaSettings.DefaultTabSize;
        }
    }

    [AvaloniaFact]
    public async Task CtrlEWTogglesWordWrapWhichSplitViewLeavesOff()
    {
        await using AppSession session = await OpenOnServiceAsync();
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor editor = session.Find<DiffEditor>("Editor");

        await session.PressAsync(PhysicalKey.E, RawInputModifiers.Control);
        await session.PressAsync(PhysicalKey.W, RawInputModifiers.Control);
        Assert.True(pr.WordWrap);
        Assert.True(editor.WordWrap);
        Assert.True(session.Find<ToggleButton>("WordWrap").IsChecked);
        Assert.True(AppSettings.Load(session.SettingsPath).WordWrap);
        Assert.False(pr.IgnoreWhitespace); // W after the chord's Ctrl+E is not Ignore whitespace
        session.Capture("71-word-wrap.png");

        // Side by side keeps rows unwrapped so they stay paired; the toggle remembers the choice for unified.
        pr.IsSplitView = true;
        await Fixture.PumpAsync(5);
        Assert.False(pr.IsWordWrapApplied);
        Assert.False(session.Find<SplitDiffView>("SplitEditor").Right.WordWrap);
        Assert.Contains("unified", pr.WordWrapTip, StringComparison.Ordinal);
        pr.IsSplitView = false;
        await Fixture.PumpAsync(5);
        Assert.True(editor.WordWrap);

        // Plain W is still Ignore whitespace.
        await session.PressAsync(PhysicalKey.W);
        Assert.True(pr.IgnoreWhitespace);
        Assert.True(pr.WordWrap);
    }

    [AvaloniaFact]
    public async Task CtrlGGoesToAHeadOrBaseLineAndOpensTheFullFileWhenTheLineIsBetweenHunks()
    {
        await using AppSession session = await OpenOnServiceAsync();
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor editor = session.Find<DiffEditor>("Editor");
        int hidden = Enumerable.Range(1, 400).First(n => !pr.CurrentDiff!.Shows(Diff.LineSide.Right, n) && n > 5);

        await session.PressAsync(PhysicalKey.G, RawInputModifiers.Control);
        Assert.True(pr.IsGoToLineOpen);
        Assert.Same(session.Find<TextBox>("GoToLineBox"), session.Window.FocusManager?.GetFocusedElement());

        session.Window.KeyTextInput("x1");
        await session.PressAsync(PhysicalKey.Enter);
        Assert.NotNull(pr.GoToLineError);
        Assert.True(session.Find<TextBlock>("GoToLineError").IsVisible);
        session.Capture("72-go-to-line-error.png");

        pr.GoToLineText = hidden.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.WaitUntilAsync(() => !pr.IsGoToLineOpen || pr.GoToLineText.Length == 0);
        Assert.Null(pr.GoToLineError);
        await Fixture.WaitUntilAsync(() => editor.FlashLine is not null);
        Assert.True(pr.ShowFullFile);
        Assert.False(pr.IsGoToLineOpen);
        Assert.Equal(pr.CurrentDiff!.DocumentLineForNewLine(hidden), editor.CaretPosition.Line);
        session.Capture("73-go-to-line.png");

        // A base line, by prefix: a removed line of this change.
        int removed = pr.CurrentDiff.Rows.First(r => r.Kind == DiffRowKind.Removed).OldNumber;
        await session.PressAsync(PhysicalKey.G, RawInputModifiers.Control);
        session.Window.KeyTextInput("b" + removed.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await session.PressAsync(PhysicalKey.Enter);
        await Fixture.PumpAsync(10);
        Assert.Equal(pr.CurrentDiff.DocumentLineForOldLine(removed), editor.CaretPosition.Line);

        // Past the end is a written reason, not a jump.
        await session.PressAsync(PhysicalKey.G, RawInputModifiers.Control);
        session.Window.KeyTextInput("99999");
        await session.PressAsync(PhysicalKey.Enter);
        Assert.StartsWith("Head line 99999 isn't shown", pr.GoToLineError, StringComparison.Ordinal);
        await session.PressAsync(PhysicalKey.Escape);
        Assert.False(pr.IsGoToLineOpen);
    }

    [AvaloniaFact]
    public async Task FindHasMatchCaseWholeWordAndRegexKeysAndF3AndStartsFromTheSelection()
    {
        await using AppSession session = await OpenOnServiceAsync();
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor editor = session.Find<DiffEditor>("Editor");

        // Select a word in the code, then Ctrl+F: find starts with it.
        TextDocument document = editor.TextView.Document!;
        int at = document.Text.IndexOf("LegacyCsv", StringComparison.Ordinal);
        Assert.True(at >= 0);
        editor.TextEditor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(editor.TextEditor.TextArea, at, at + "LegacyCsv".Length);
        editor.TextEditor.TextArea.Focus();
        await session.PressAsync(PhysicalKey.F, RawInputModifiers.Control);
        Assert.True(pr.Find.IsFindOpen);
        Assert.Equal("LegacyCsv", pr.Find.FindQuery);
        int all = pr.Find.FindMatches.Count;
        Assert.True(all > 1);

        // Alt+C matches case; Alt+W whole words only; Alt+E regular expressions.
        session.Window.KeyTextInput("x");
        pr.Find.FindQuery = "legacycsv";
        Assert.Equal(all, pr.Find.FindMatches.Count);
        await session.PressAsync(PhysicalKey.C, RawInputModifiers.Alt);
        Assert.True(pr.Find.FindMatchCase);
        Assert.Empty(pr.Find.FindMatches);
        Assert.Equal("No matches", pr.Find.FindStatus);
        await session.PressAsync(PhysicalKey.C, RawInputModifiers.Alt);

        await session.PressAsync(PhysicalKey.W, RawInputModifiers.Alt);
        Assert.True(pr.Find.FindWholeWord);
        Assert.True(pr.Find.FindMatches.Count < all);
        await session.PressAsync(PhysicalKey.W, RawInputModifiers.Alt);

        await session.PressAsync(PhysicalKey.E, RawInputModifiers.Alt);
        Assert.True(pr.Find.FindUseRegex);
        pr.Find.FindQuery = "LegacyCsv(";
        Assert.Empty(pr.Find.FindMatches);
        Assert.Equal("Invalid pattern: a ( has no matching )", pr.Find.FindError);
        Assert.True(session.Find<TextBlock>("FindError").IsVisible);
        session.Capture("74-find-regex-error.png");
        pr.Find.FindQuery = @"LegacyCsv\w+";
        Assert.Null(pr.Find.FindError);
        Assert.NotEmpty(pr.Find.FindMatches);
        Assert.True(session.Find<ToggleButton>("FindUseRegex").IsChecked);
        session.Capture("75-find-regex.png");

        // F3 / Shift+F3 step from anywhere, even with the code focused.
        session.Window.Focus();
        int index = pr.Find.FindIndex;
        await session.PressAsync(PhysicalKey.F3);
        Assert.Equal((index + 1) % pr.Find.FindMatches.Count, pr.Find.FindIndex);
        await session.PressAsync(PhysicalKey.F3, RawInputModifiers.Shift);
        Assert.Equal(index, pr.Find.FindIndex);
    }

    [AvaloniaFact]
    public async Task CtrlShiftArrowsWalkTheOccurrencesOfTheWordAtTheCaret()
    {
        await using AppSession session = await OpenOnServiceAsync();
        DiffEditor editor = session.Find<DiffEditor>("Editor");

        // A name used at least three times in the shown diff.
        string word = System.Text.RegularExpressions.Regex.Matches(editor.Diff!.Text, @"\b[A-Za-z_]\w{5,}\b")
            .Select(m => m.Value)
            .First(w => OccurrenceHighlighter.Find(editor.Diff, w).Count >= 3);
        IReadOnlyList<FindMatch> hits = OccurrenceHighlighter.Find(editor.Diff, word);
        Caret caret = editor.TextEditor.TextArea.Caret;
        caret.Line = hits[0].DocumentLine;
        caret.Column = hits[0].Column + 2;
        editor.TextEditor.TextArea.Focus();
        await Fixture.WaitUntilAsync(() => editor.OccurrenceWord == word);
        Assert.Equal(hits.Count, editor.Occurrences.Count);
        session.Capture("76-occurrences.png");

        await session.PressAsync(PhysicalKey.ArrowDown, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(new DocumentPosition(hits[1].DocumentLine, hits[1].Column), editor.CaretPosition);
        await session.PressAsync(PhysicalKey.ArrowUp, RawInputModifiers.Control | RawInputModifiers.Shift);
        Assert.Equal(new DocumentPosition(hits[0].DocumentLine, hits[0].Column), editor.CaretPosition);
    }

    [AvaloniaFact]
    public async Task CtrlMChordsOutlineTheFullFileAndSayWhyNotInChangesView()
    {
        await using AppSession session = await OpenOnServiceAsync();
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor editor = session.Find<DiffEditor>("Editor");

        // Changes only: nothing to outline, and the app says why.
        await session.PressAsync(PhysicalKey.M, RawInputModifiers.Control);
        await session.PressAsync(PhysicalKey.O, RawInputModifiers.Control);
        Assert.Equal("Collapsing works in the full-file view (X).", pr.Toast);

        pr.ShowFullFile = true;
        await Fixture.WaitUntilAsync(() => editor.Structure.Ranges.Count > 0);
        Assert.True(editor.Outlining.IsActive);

        await session.PressAsync(PhysicalKey.M, RawInputModifiers.Control);
        await session.PressAsync(PhysicalKey.O, RawInputModifiers.Control);
        Assert.Contains(editor.Outlining.Sections, s => s.IsFolded);
        session.Capture("77-collapse-to-definitions.png");

        await session.PressAsync(PhysicalKey.M, RawInputModifiers.Control);
        await session.PressAsync(PhysicalKey.L);
        Assert.DoesNotContain(editor.Outlining.Sections, s => s.IsFolded);
    }

    [AvaloniaFact]
    public async Task TheKeysAreListedUnderTheQuestionMark()
    {
        await using AppSession session = await OpenOnServiceAsync();
        await session.PressAsync(PhysicalKey.Slash, RawInputModifiers.Shift);
        Assert.True(session.PullRequest.IsKeysOpen);
        await Fixture.PumpAsync(5);
        Assert.True(session.Find<StackPanel>("CodeKeysSection").IsEffectivelyVisible);
        List<string?> keys = session.Find<StackPanel>("CodeKeysSection").GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Ctrl+G", keys);
        Assert.Contains("Ctrl+E, W", keys);
        Assert.Contains("Ctrl+M, M", keys);
        Assert.Contains("Alt+C W E", keys);

        // Symbol navigation: references, implementation, callers, base, results, symbol, outline, lens.
        Assert.Contains("⇧F12", keys);
        Assert.Contains("F8  ⇧F8", keys);
        Assert.Contains("Ctrl+F12", keys);
        Assert.Contains("Ctrl+K, Ctrl+T", keys);
        Assert.Contains("Alt+Home", keys);
        Assert.Contains("Ctrl+T", keys);
        Assert.Contains("Ctrl+F2", keys);
        Assert.Contains("Alt+2", keys);
    }
}
