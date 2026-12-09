using Avalonia.Controls;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App;

/// <summary>
/// Capture steps for navigation, run after <see cref="DevCapture"/>'s own. A name is found
/// in the shown file as a whole word; <c>Name@2</c> takes its second use. Steps: <c>filepath:path</c> (a changed file by
/// path), <c>source:path</c> (a file outside the change), <c>symbols</c> (wait for the shown file's symbols),
/// <c>symbolsloading</c> (the status line while the workspace loads), <c>caret:Name</c>, <c>ctrlhover:Name</c> (the
/// Ctrl-hover link, as if Ctrl were held over it), <c>definition:Name</c> (F12 there), <c>peek:Name</c> (Alt+F12),
/// <c>hover:Name</c> (Ctrl+K, Ctrl+I), <c>menu:Name</c> (the code menu), <c>closemenu</c>, <c>closepeek</c>,
/// <c>back</c>, <c>forward</c>, <c>esc</c>.
/// </summary>
internal static class DevCaptureNavigation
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
            case "filepath" when pr.Files.FirstOrDefault(f => f.Path == argument) is { } file:
                pr.ShowTab(PullRequestTab.Files);
                await pr.SelectFileAsync(file).ConfigureAwait(true);
                break;
            case "source":
                await pr.OpenSourceAsync(argument).ConfigureAwait(true);
                break;
            case "symbols":
                await WaitForSymbolsAsync(pr).ConfigureAwait(true);
                break;
            case "symbolsloading":
                await pr.ApplyAsync(new PullRequestEvent
                {
                    Progress = new AnalysisProgress { Stage = PullRequestViewModel.SymbolsStage, Message = "Loading symbols: reading 67 C# files and 2 project files…" },
                }).ConfigureAwait(true);
                break;
            case "caret" when view is not null:
                await PlaceCaretAsync(view, pr, argument).ConfigureAwait(true);
                break;
            case "ctrlhover" when view is not null && await PlaceCaretAsync(view, pr, argument, moveCaret: false).ConfigureAwait(true) is { } at:
                (pr.ShowsSplit ? view.SplitEditor.Right : view.Editor).ShowLinkAt(at);
                break;
            case "definition" when view is not null && await PlaceCaretAsync(view, pr, argument).ConfigureAwait(true) is not null:
                await pr.GoToDefinitionAtCaretAsync().ConfigureAwait(true);
                await Task.Delay(700).ConfigureAwait(true);
                break;
            case "peek" when view is not null && await PlaceCaretAsync(view, pr, argument).ConfigureAwait(true) is not null:
                await pr.PeekDefinitionAtCaretAsync().ConfigureAwait(true);
                await Task.Delay(700).ConfigureAwait(true);
                break;
            case "hover" when view is not null && await PlaceCaretAsync(view, pr, argument).ConfigureAwait(true) is not null:
                await pr.ShowHoverAtCaretAsync().ConfigureAwait(true);
                break;
            case "menu" when view is not null && await PlaceCaretAsync(view, pr, argument).ConfigureAwait(true) is not null:
                view.OpenCodeMenuAtCaret();
                break;
            case "closemenu" or "esc":
                pr.CloseNavigationSurface();
                break;
            case "closepeek":
                pr.ClosePeek();
                break;
            case "back":
                await pr.GoBackAsync().ConfigureAwait(true);
                await Task.Delay(500).ConfigureAwait(true);
                break;
            case "forward":
                await pr.GoForwardAsync().ConfigureAwait(true);
                await Task.Delay(500).ConfigureAwait(true);
                break;
        }
    }

    internal static async Task WaitForSymbolsAsync(PullRequestViewModel pr)
    {
        DateTime deadline = App.Time.GetUtcNow().UtcDateTime.AddSeconds(60);
        while (App.Time.GetUtcNow().UtcDateTime < deadline && !pr.CurrentSymbols.IsReady(LineSide.Right) && pr.FileSymbolsNote is null)
        {
            await Task.Delay(200).ConfigureAwait(true);
        }

        await Task.Delay(300).ConfigureAwait(true);
    }

    /// <summary>Puts the caret on a name's use in the shown file and scrolls it into view; null when it isn't there.</summary>
    internal static async Task<FilePosition?> PlaceCaretAsync(PullRequestView view, PullRequestViewModel pr, string argument, bool moveCaret = true)
    {
        await WaitForSymbolsAsync(pr).ConfigureAwait(true);
        (string word, int nth) = argument.IndexOf('@', StringComparison.Ordinal) is var at and > 0
            ? (argument[..at], int.Parse(argument[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture))
            : (argument, 1);
        DiffEditor editor = pr.ShowsSplit ? view.SplitEditor.Right : view.Editor;
        if (editor.Diff is not { } diff || OccurrenceHighlighter.Find(diff, word).Skip(nth - 1).FirstOrDefault() is not { } match)
        {
            return null;
        }

        DocumentPosition position = new(match.DocumentLine, match.Column + 1);
        if (moveCaret)
        {
            editor.TextEditor.TextArea.Focus();
            editor.PlaceCaret(position);
        }

        await editor.RevealDocumentLineAsync(match.DocumentLine, null).ConfigureAwait(true);
        await Task.Delay(200).ConfigureAwait(true);
        return editor.ToFilePosition(position);
    }
}
