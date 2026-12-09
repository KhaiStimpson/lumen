using System.Globalization;
using Avalonia.Controls;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using Lumen.App.Diff;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App;

/// <summary>
/// Capture steps for the code area's reading comfort, run after <see cref="DevCapture"/>'s
/// own: <c>zoom:150</c>, <c>zoomin</c>, <c>zoomout</c>, <c>zoomreset</c>; <c>fullfile</c>, <c>changes</c>; <c>wrap</c>;
/// <c>narrow:W</c> (code area width, to show wrapping); <c>goto:N</c> / <c>gotobase:N</c> (go), <c>gotobar:N</c> (the
/// bar open with N typed); <c>find:text</c>, <c>findcase</c>, <c>findword</c>, <c>findregex:pattern</c>, <c>closefind</c>;
/// <c>occurrence:word</c> (caret on the word's first use); <c>scroll:N</c> (head line N at the top);
/// <c>collapse</c> (to definitions), <c>foldall</c>, <c>foldhere:N</c>; <c>tabsample</c> (a synthetic tab-indented file,
/// since no fixture has one); <c>pairsample</c> (a synthetic replaced run for word highlights).
/// </summary>
internal static class DevCaptureCodeArea
{
    public static async Task ApplyAsync(Window window, MainWindowViewModel viewModel, string step)
    {
        if (viewModel.PullRequest is not { } pr)
        {
            return;
        }

        PullRequestView? view = window.GetVisualDescendants().OfType<PullRequestView>().FirstOrDefault();
        DiffEditor? editor = pr.IsSplitView ? view?.SplitEditor.Right : view?.Editor;
        (string name, string argument) = step.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 ? (step[..colon], step[(colon + 1)..]) : (step, "");
        int Number() => int.Parse(argument, CultureInfo.InvariantCulture);

        switch (name)
        {
            case "zoom":
                CodeAreaSettings.Current.Zoom = Number();
                break;
            case "zoomin":
                CodeAreaSettings.Current.ZoomIn();
                break;
            case "zoomout":
                CodeAreaSettings.Current.ZoomOut();
                break;
            case "zoomreset":
                CodeAreaSettings.Current.ResetZoom();
                break;
            case "fullfile":
                pr.ShowFullFile = true;
                await Task.Delay(800).ConfigureAwait(true);
                break;
            case "changes":
                pr.ShowFullFile = false;
                break;
            case "wrap":
                pr.ToggleWordWrap();
                break;
            case "narrow" when view is not null:
                view.FindControl<Grid>("Layout")!.ColumnDefinitions[4].Width = new GridLength(Math.Max(0, window.Bounds.Width - Number()));
                break;
            case "goto" or "gotobase":
                pr.OpenGoToLine();
                pr.GoToLineBase = name == "gotobase";
                pr.GoToLineText = argument;
                await pr.GoToLineAsync().ConfigureAwait(true);
                await Task.Delay(300).ConfigureAwait(true);
                break;
            case "gotobar":
                pr.OpenGoToLine();
                pr.GoToLineText = argument;
                break;
            case "find":
                pr.Find.OpenFindWith(argument);
                break;
            case "closefind":
                pr.Find.CloseFind();
                break;
            case "findcase":
                pr.Find.FindMatchCase = !pr.Find.FindMatchCase;
                break;
            case "findword":
                pr.Find.FindWholeWord = !pr.Find.FindWholeWord;
                break;
            case "findregex":
                pr.Find.FindUseRegex = true;
                pr.Find.OpenFindWith(null);
                pr.Find.FindQuery = argument;
                break;
            case "occurrence" when editor?.Diff is { } diff:
                IReadOnlyList<FindMatch> hits = OccurrenceHighlighter.Find(diff, argument);
                if (hits.Count > 0)
                {
                    Caret caret = editor.TextEditor.TextArea.Caret;
                    caret.Line = hits[0].DocumentLine;
                    caret.Column = hits[0].Column + 2;
                    editor.TextEditor.TextArea.Focus();
                    await editor.RevealDocumentLineAsync(hits[0].DocumentLine, null).ConfigureAwait(true);
                    await Task.Delay(OccurrenceHighlighter.Delay * 2).ConfigureAwait(true);
                }

                break;
            case "scroll" when editor?.Diff?.DocumentLineForNewLine(Number()) is { } line:
                await editor.RevealDocumentLineAtTopAsync(line, null).ConfigureAwait(true);
                break;
            case "collapse" when editor is not null:
                editor.CollapseToDefinitions();
                break;
            case "foldall" when editor is not null:
                editor.ToggleAllOutlining();
                break;
            case "foldhere" when editor?.Diff?.DocumentLineForNewLine(Number()) is { } line:
                editor.TextEditor.TextArea.Caret.Line = line;
                editor.ToggleOutliningAtCaret();
                break;
            case "tabsample":
                pr.CurrentDiff = DiffDocument.Build(TabSample(), Array.Empty<CardAnchor>());
                break;
            case "pairsample":
                pr.CurrentDiff = DiffDocument.Build(PairSample(), Array.Empty<CardAnchor>());
                break;
        }
    }

    private static FileDiff Sample(string path, params (DiffLineKind Kind, int Old, int New, string Text)[] lines)
    {
        DiffHunk hunk = new() { Header = "@@ -1 +1 @@" };
        foreach ((DiffLineKind kind, int old, int @new, string text) in lines)
        {
            hunk.Lines.Add(new DiffLine { Kind = kind, OldNumber = old, NewNumber = @new, Text = text });
        }

        FileDiff diff = new() { Path = path };
        diff.Hunks.Add(hunk);
        return diff;
    }

    /// <summary>Tab-indented script, so tab stops show (the fixtures are all space-indented).</summary>
    private static FileDiff TabSample() => Sample(
        "tools/sample/main.js",
        (DiffLineKind.Context, 1, 1, "function total(lines) {"),
        (DiffLineKind.Context, 2, 2, "\tlet sum = 0;"),
        (DiffLineKind.Context, 3, 3, "\tfor (const line of lines) {"),
        (DiffLineKind.Removed, 4, 0, "\t\tsum += line.price;"),
        (DiffLineKind.Added, 0, 4, "\t\tsum += line.price * line.quantity;"),
        (DiffLineKind.Added, 0, 5, "\t\tif (line.discount) {"),
        (DiffLineKind.Added, 0, 6, "\t\t\tsum -= line.discount;\t// per line"),
        (DiffLineKind.Added, 0, 7, "\t\t}"),
        (DiffLineKind.Context, 5, 8, "\t}"),
        (DiffLineKind.Context, 6, 9, "\treturn sum;"),
        (DiffLineKind.Context, 7, 10, "}"));

    /// <summary>A replaced run where two lines change a word or two and one is rewritten (no confetti on that one).</summary>
    private static FileDiff PairSample() => Sample(
        "src/Shop.Web/Services/OrderTotals.cs",
        (DiffLineKind.Context, 1, 1, "public decimal Total(Order order)"),
        (DiffLineKind.Context, 2, 2, "{"),
        (DiffLineKind.Removed, 3, 0, "    var subtotal = order.Lines.Sum(l => l.Price);"),
        (DiffLineKind.Removed, 4, 0, "    var tax = subtotal * 0.2m;"),
        (DiffLineKind.Removed, 5, 0, "    return subtotal + tax;"),
        (DiffLineKind.Added, 0, 3, "    var subtotal = order.Lines.Sum(l => l.Price * l.Quantity);"),
        (DiffLineKind.Added, 0, 4, "    var tax = subtotal * _taxRates.For(order.Region);"),
        (DiffLineKind.Added, 0, 5, "    return Math.Round(subtotal + tax - order.Discount, 2, MidpointRounding.ToEven);"),
        (DiffLineKind.Context, 6, 6, "}"));
}
