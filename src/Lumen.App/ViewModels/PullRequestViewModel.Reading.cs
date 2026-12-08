using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>A line to go to (Ctrl+G), on the head side unless the reader asked for the base.</summary>
public sealed record GoToLineRequest(LineSide Side, int Line, int DocumentLine);

/// <summary>Reading comfort (docs/code-area.md, part 1): word wrap and go to line.</summary>
public sealed partial class PullRequestViewModel
{
    // Word wrap (Ctrl+E, W) ---------------------------------------------------------------------------

    /// <summary>Wrap long lines in the unified diff. The shell persists it per user; the split view stays unwrapped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WordWrapTip), nameof(IsWordWrapApplied))]
    public partial bool WordWrap { get; set; }

    /// <summary>Wrap is on and the view can show it (the split view keeps rows unwrapped so they stay paired).</summary>
    public bool IsWordWrapApplied => WordWrap && !ShowsSplit;

    public string WordWrapTip => IsSplitView
        ? "Word wrap applies to the unified view; side by side keeps rows unwrapped so they stay aligned (Ctrl+E, W)"
        : WordWrap ? "Stop wrapping long lines (Ctrl+E, W)" : "Wrap long lines (Ctrl+E, W)";

    partial void OnIsSplitViewChanged(bool value)
    {
        OnPropertyChanged(nameof(WordWrapTip));
        OnPropertyChanged(nameof(IsWordWrapApplied));
        OnPropertyChanged(nameof(ShowsSplit));
    }

    [RelayCommand]
    public void ToggleWordWrap() => WordWrap = !WordWrap;

    // Go to line (Ctrl+G) -----------------------------------------------------------------------------

    [ObservableProperty]
    public partial bool IsGoToLineOpen { get; set; }

    [ObservableProperty]
    public partial string GoToLineText { get; set; } = "";

    partial void OnGoToLineTextChanged(string value) => GoToLineError = null;

    /// <summary>Target the base side (deleted and unchanged lines by their old numbers) instead of the head.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoToLineHint))]
    public partial bool GoToLineBase { get; set; }

    /// <summary>Why the last attempt couldn't go anywhere, in words; null otherwise.</summary>
    [ObservableProperty]
    public partial string? GoToLineError { get; private set; }

    /// <summary>"Head line (1–412) · b for base" — what the box accepts.</summary>
    public string GoToLineHint
    {
        get
        {
            var side = GoToLineBase ? LineSide.Left : LineSide.Right;
            var last = Math.Max(CurrentDiff?.LastLine(side) ?? 0, side == LineSide.Right ? SelectedFileLength : 0);
            var name = GoToLineBase ? "Base" : "Head";
            return last > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{name} line (1–{last})")
                : $"{name} line";
        }
    }

    /// <summary>Lines in the head file, when it has been read (full-file view).</summary>
    private int SelectedFileLength => SelectedFile is { } file && _headCache.GetValueOrDefault(file.Path) is { } text
        ? text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n').Length
        : 0;

    /// <summary>The view reveals the line: the editor flashes it and springs it into view.</summary>
    public event EventHandler<GoToLineRequest>? GoToLineRequested;

    /// <summary>Asks the view to focus the go-to-line box.</summary>
    public event EventHandler? GoToLineFocusRequested;

    [RelayCommand]
    public void OpenGoToLine()
    {
        GoToLineError = null;
        IsGoToLineOpen = true;
        OnPropertyChanged(nameof(GoToLineHint));
        GoToLineFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void CloseGoToLine()
    {
        IsGoToLineOpen = false;
        GoToLineText = "";
        GoToLineError = null;
    }

    [RelayCommand]
    public void ToggleGoToLineSide() => GoToLineBase = !GoToLineBase;

    /// <summary>
    /// Goes to the typed line: "120" on the head side (or the base, when chosen), "b120" or "-120" on the base. A line
    /// that the changes-only view doesn't show opens the full file first. Returns false, with a written reason in
    /// <see cref="GoToLineError"/>, when there is nowhere to go.
    /// </summary>
    [RelayCommand]
    public async Task<bool> GoToLineAsync()
    {
        var text = GoToLineText.Trim();
        var side = GoToLineBase ? LineSide.Left : LineSide.Right;
        if (text.StartsWith('b') || text.StartsWith('B') || text.StartsWith('-'))
        {
            side = LineSide.Left;
            text = text[1..].Trim();
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var line) || line < 1)
        {
            GoToLineError = "Type a line number, e.g. 120 (or b120 for the base side).";
            return false;
        }

        if (CurrentDiff is not { IsEmpty: false } diff)
        {
            GoToLineError = "No file is open.";
            return false;
        }

        // Not among the hunks: the full file has every head line (and, around the changes, the base lines too).
        if (!diff.Shows(side, line) && !ShowFullFile && ScopeEndsAtHead && !IsSourceView)
        {
            ShowFullFile = true;
            await FullFileLoad.ConfigureAwait(true);
            diff = CurrentDiff ?? diff;
        }

        if (!diff.Shows(side, line))
        {
            var last = diff.LastLine(side);
            GoToLineError = side == LineSide.Right
                ? string.Create(CultureInfo.InvariantCulture, $"Head line {line} isn't shown; this view goes up to line {last}.")
                : string.Create(CultureInfo.InvariantCulture, $"Base line {line} isn't shown; this view goes up to base line {last}.");
            return false;
        }

        var documentLine = side == LineSide.Left ? diff.DocumentLineForOldLine(line)!.Value : diff.DocumentLineForNewLine(line)!.Value;
        GoToLineError = null;
        IsGoToLineOpen = false;
        GoToLineText = "";
        RecordJump();
        GoToLineRequested?.Invoke(this, new GoToLineRequest(side, line, documentLine));
        return true;
    }
}
