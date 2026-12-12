using Avalonia.Controls;
using Avalonia.Input;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>
/// Keys for references and structure, Visual Studio's: Shift+F12 find all references,
/// Ctrl+F12 go to implementation, Ctrl+K Ctrl+T callers (VS's call hierarchy chord), Alt+Home go to base, F8 / Shift+F8
/// next / previous result, Ctrl+T go to symbol, Ctrl+F2 the outline (VS's navigation bar), Alt+2 the lens of the
/// member at the caret (VS's CodeLens references key).
/// </summary>
public sealed partial class MainWindow
{
    private async Task<bool> OnStructureKeyAsync(MainWindowViewModel vm, TextBox? focused, KeyEventArgs e)
    {
        PullRequestViewModel? pr = vm.PullRequest;

        // Ctrl+K, Ctrl+T: the palette that Ctrl+K opened gives way to the callers of the symbol at the caret.
        if (focused?.Name == "GoToFile" && e.Key == Key.T && e.KeyModifiers == KeyModifiers.Control)
        {
            if (_paletteChord is { } opened && App.Time.GetUtcNow().UtcDateTime - opened <= ChordTimeout && vm.Palette.Query.Length == 0 && pr is not null)
            {
                _paletteChord = null;
                vm.Palette.Close();
                Focus();
                pr.ShowTab(PullRequestTab.Files);
                await pr.FindCallersAtCaretAsync().ConfigureAwait(true);
                return true;
            }

            OpenSymbolPalette(vm);
            return true;
        }

        if (e.Key == Key.T && e.KeyModifiers == KeyModifiers.Control)
        {
            OpenSymbolPalette(vm);
            return true;
        }

        // The outline's filter box: arrows pick, Enter goes, Esc closes; typing filters.
        if (focused?.Name == "OutlineFilter" && pr?.Outline is { } outline)
        {
            switch (e.Key)
            {
                case Key.Down:
                    outline.Move(+1);
                    return true;
                case Key.Up:
                    outline.Move(-1);
                    return true;
                case Key.PageDown:
                    outline.Move(+10);
                    return true;
                case Key.PageUp:
                    outline.Move(-10);
                    return true;
                case Key.Enter:
                    Focus();
                    await outline.OpenAsync(null).ConfigureAwait(true);
                    return true;
                case Key.Escape:
                    outline.Close();
                    CodeView?.CaretEditor.TextEditor.TextArea.Focus();
                    return true;
                default:
                    return false;
            }
        }

        if (pr is null || (focused is not null && e.Key != Key.F8))
        {
            return false;
        }

        switch (e.Key, e.KeyModifiers)
        {
            case (Key.F12, KeyModifiers.Shift):
                pr.ShowTab(PullRequestTab.Files);
                await pr.FindAllReferencesAtCaretAsync().ConfigureAwait(true);
                return true;
            case (Key.F12, KeyModifiers.Control):
                pr.ShowTab(PullRequestTab.Files);
                await pr.GoToImplementationAtCaretAsync().ConfigureAwait(true);
                return true;
            case (Key.Home, KeyModifiers.Alt):
                pr.ShowTab(PullRequestTab.Files);
                await pr.GoToBaseAtCaretAsync().ConfigureAwait(true);
                return true;
            case (Key.F8, KeyModifiers.None):
                await pr.StepReferenceAsync(+1).ConfigureAwait(true);
                return true;
            case (Key.F8, KeyModifiers.Shift):
                await pr.StepReferenceAsync(-1).ConfigureAwait(true);
                return true;
            case (Key.F2, KeyModifiers.Control):
                pr.ShowTab(PullRequestTab.Files);
                pr.ToggleOutline();
                return true;
            case (Key.D2, KeyModifiers.Alt):
                await pr.OpenLensAtCaretAsync().ConfigureAwait(true);
                return true;
        }

        return false;
    }

    private void OpenSymbolPalette(MainWindowViewModel vm)
    {
        RememberFocusForPalette();
        vm.Palette.OpenSymbols();
        if (this.FindControl<TextBox>("GoToFile") is { } box)
        {
            box.Focus();
            box.CaretIndex = box.Text?.Length ?? 0;
        }
    }
}
