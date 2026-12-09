using System.Globalization;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App;

/// <summary>
/// Capture steps for references and structure, run after the other capture steps. A name is
/// found in the shown file as a whole word (<c>Name@2</c> for its second use), as in <see cref="DevCaptureNavigation"/>.
/// Steps: <c>refs:Name</c> (Shift+F12, waits for the final list), <c>refsstreaming:Name</c> (the panel part-way through
/// a search: the real results' first third, "searched X of Y"), <c>refsfilter:all|in|out</c>, <c>refsnext</c> (F8),
/// <c>refsheight:N</c>, <c>impl:Name</c> (Ctrl+F12), <c>callers:Name</c>, <c>bases:Name</c>, <c>symbol:query</c>
/// (Ctrl+T and the query, waits for the answer), <c>outline</c> (Ctrl+F2), <c>outlinefilter:text</c>, <c>lenses</c>
/// (waits for the counts), <c>lensesoff</c> / <c>lenseson</c>, <c>unfold</c> (open the file's mechanical folds),
/// <c>baseat:line:column</c> (caret on a removed line), <c>basedef:line:column</c> (F12 there),
/// <c>basehover:line:column</c>, <c>baserefs:line:column</c>, <c>closerefs</c>, <c>closepalette</c>, <c>closebars</c> (go to line, find, the topmost surface), <c>rightpane:on|off</c>.
/// </summary>
internal static class DevCaptureReferences
{
    public static async Task ApplyAsync(Window window, MainWindowViewModel viewModel, string step)
    {
        if (viewModel.PullRequest is not { } pr)
        {
            return;
        }

        PullRequestView? view = window.GetVisualDescendants().OfType<PullRequestView>().FirstOrDefault();
        (string name, string argument) = step.IndexOf(':', StringComparison.Ordinal) is var colon and > 0 ? (step[..colon], step[(colon + 1)..]) : (step, "");
        switch (name)
        {
            case "refs" when view is not null && await DevCaptureNavigation.PlaceCaretAsync(view, pr, argument).ConfigureAwait(true) is not null:
                await pr.FindAllReferencesAtCaretAsync().ConfigureAwait(true);
                await Task.Delay(400).ConfigureAwait(true);
                break;
            case "refsstreaming" when view is not null && await DevCaptureNavigation.PlaceCaretAsync(view, pr, argument).ConfigureAwait(true) is not null:
                await pr.FindAllReferencesAtCaretAsync().ConfigureAwait(true);
                if (pr.References is { } done)
                {
                    List<SymbolUsage> first = done.Rows.Take(Math.Max(2, done.Rows.Count / 3)).Select(r => r.Usage).ToList();
                    pr.ShowSearchInProgress(UsageSearch.References, done.Symbol, done.SymbolKind, first, 23, 67);
                }

                break;
            case "refsfilter" when pr.References is { } panel:
                panel.Filter = argument switch { "in" => ReferenceFilter.InChange, "out" => ReferenceFilter.Outside, _ => ReferenceFilter.All };
                break;
            case "refsnext":
                await pr.StepReferenceAsync(+1).ConfigureAwait(true);
                await Task.Delay(500).ConfigureAwait(true);
                break;
            case "refsheight" when view?.FindControl<Grid>("CodeAndResults") is { } grid:
                grid.RowDefinitions[2].Height = new GridLength(double.Parse(argument, CultureInfo.InvariantCulture));
                break;
            case "closerefs":
                pr.CloseReferencesPanel();
                break;
            case "impl" or "callers" or "bases" when view is not null && await DevCaptureNavigation.PlaceCaretAsync(view, pr, argument).ConfigureAwait(true) is not null:
                await (name switch
                {
                    "impl" => pr.GoToImplementationAtCaretAsync(),
                    "callers" => pr.FindCallersAtCaretAsync(),
                    _ => pr.GoToBaseAtCaretAsync(),
                }).ConfigureAwait(true);
                await Task.Delay(500).ConfigureAwait(true);
                break;
            case "symbol":
                viewModel.Palette.OpenSymbols();
                viewModel.Palette.Query = CommandPaletteViewModel.SymbolPrefix + argument;
                await Task.Delay(50).ConfigureAwait(true);
                await viewModel.Palette.SymbolSearchTask.ConfigureAwait(true);
                window.FindControl<TextBox>("GoToFile")?.Focus();
                break;
            case "closepalette":
                viewModel.Palette.Close();
                break;
            case "closebars":
                pr.CloseGoToLine();
                pr.Find.CloseFind();
                pr.CloseNavigationSurface();
                break;
            case "outline":
                await DevCaptureNavigation.WaitForSymbolsAsync(pr).ConfigureAwait(true);
                pr.ShowTab(PullRequestTab.Files);
                pr.OpenOutline();
                break;
            case "outlinefilter" when pr.Outline is { } outline:
                outline.Filter = argument;
                break;
            case "lenses":
                await DevCaptureNavigation.WaitForSymbolsAsync(pr).ConfigureAwait(true);
                for (int i = 0; i < 100 && !(pr.Lenses.Count > 0 && pr.Lenses.All(l => l.IsLoaded)); i++)
                {
                    await Task.Delay(100).ConfigureAwait(true);
                }

                break;
            case "lensesoff":
                CodeAreaSettings.Current.MemberLenses = false;
                break;
            case "lenseson":
                CodeAreaSettings.Current.MemberLenses = true;
                break;
            case "unfold":
                pr.ToggleFileFolds();
                break;
            case "rightpane":
                pr.IsRightPaneOpen = argument == "on";
                break;
            case "baseat" or "basedef" or "basehover" or "baserefs" when view is not null && BasePosition(argument) is { } position:
                await WaitForBaseAsync(pr).ConfigureAwait(true);
                DiffEditor editor = pr.ShowsSplit ? view.SplitEditor.Left : view.Editor;
                if (editor.ToDocumentPosition(position) is not { } at)
                {
                    break;
                }

                editor.TextEditor.TextArea.Focus();
                editor.PlaceCaret(at with { Column = at.Column + 1 });
                await editor.RevealDocumentLineAsync(at.Line, null).ConfigureAwait(true);
                await Task.Delay(200).ConfigureAwait(true);
                await (name switch
                {
                    "basedef" => pr.GoToDefinitionAtCaretAsync(),
                    "basehover" => pr.ShowHoverAtCaretAsync(),
                    "baserefs" => pr.FindAllReferencesAtCaretAsync(),
                    _ => Task.CompletedTask,
                }).ConfigureAwait(true);
                await Task.Delay(400).ConfigureAwait(true);
                break;
        }
    }

    private static FilePosition? BasePosition(string argument) =>
        argument.Split(':') is [var line, var column]
            ? new FilePosition(LineSide.Left, int.Parse(line, CultureInfo.InvariantCulture), int.Parse(column, CultureInfo.InvariantCulture))
            : null;

    private static async Task WaitForBaseAsync(PullRequestViewModel pr)
    {
        for (int i = 0; i < 300 && !pr.CurrentSymbols.IsReady(LineSide.Left); i++)
        {
            await Task.Delay(200).ConfigureAwait(true);
        }
    }
}
