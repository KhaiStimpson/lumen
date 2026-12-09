using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>Find in file (Ctrl+F): the query, its options and the matches in the shown file.</summary>
public sealed partial class FindInFileViewModel : ObservableObject
{
    private DiffDocument? _document;

    [ObservableProperty]
    public partial bool IsFindOpen { get; set; }

    [ObservableProperty]
    public partial string FindQuery { get; set; } = "";

    /// <summary>Document lines (1-based), column and length of each match in the shown file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FindStatus))]
    public partial IReadOnlyList<FindMatch> FindMatches { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FindStatus), nameof(CurrentFindMatch))]
    public partial int FindIndex { get; private set; } = -1;

    public FindMatch? CurrentFindMatch => FindIndex >= 0 && FindIndex < FindMatches.Count ? FindMatches[FindIndex] : null;

    public string FindStatus => FindQuery.Length == 0 || FindError is not null ? "" : FindMatches.Count == 0 ? "No matches"
        : string.Create(CultureInfo.InvariantCulture, $"{FindIndex + 1} of {FindMatches.Count}");

    /// <summary>Match case (Alt+C).</summary>
    [ObservableProperty]
    public partial bool FindMatchCase { get; set; }

    /// <summary>Match whole word (Alt+W).</summary>
    [ObservableProperty]
    public partial bool FindWholeWord { get; set; }

    /// <summary>Use regular expressions (Alt+E).</summary>
    [ObservableProperty]
    public partial bool FindUseRegex { get; set; }

    /// <summary>Why the query can't run (an invalid regular expression), written out; null when it can.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FindStatus), nameof(HasFindError))]
    public partial string? FindError { get; private set; }

    public bool HasFindError => FindError is not null;

    partial void OnFindMatchCaseChanged(bool value) => RunFind(keepPosition: true);

    partial void OnFindWholeWordChanged(bool value) => RunFind(keepPosition: true);

    partial void OnFindUseRegexChanged(bool value) => RunFind(keepPosition: true);

    [RelayCommand]
    public void ToggleFindMatchCase() => FindMatchCase = !FindMatchCase;

    [RelayCommand]
    public void ToggleFindWholeWord() => FindWholeWord = !FindWholeWord;

    [RelayCommand]
    public void ToggleFindUseRegex() => FindUseRegex = !FindUseRegex;

    /// <summary>
    /// Ctrl+F with text selected in the code: find opens with that text (escaped when regular expressions are on).
    /// Without a selection the last query stays.
    /// </summary>
    public void OpenFindWith(string? selection)
    {
        if (!string.IsNullOrEmpty(selection))
        {
            FindQuery = FindUseRegex ? System.Text.RegularExpressions.Regex.Escape(selection) : selection;
        }

        IsFindOpen = true;
        FindFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Asks the view to focus (and select) the find box, even when find is already open.</summary>
    public event EventHandler? FindFocusRequested;

    /// <summary>F3 / Shift+F3: the next or previous match; with no query yet, opens find.</summary>
    public void FindAgain(int direction)
    {
        if (FindQuery.Length == 0)
        {
            OpenFindWith(null);
            return;
        }

        StepFind(direction);
    }

    /// <summary>Asks the view to show the current match.</summary>
    public event EventHandler<FindMatch>? FindMatchRequested;

    [RelayCommand]
    public void OpenFind() => IsFindOpen = true;

    [RelayCommand]
    public void CloseFind()
    {
        IsFindOpen = false;
        FindQuery = "";
    }

    partial void OnFindQueryChanged(string value) => RunFind(keepPosition: false);

    [RelayCommand]
    public void FindNext() => StepFind(+1);

    [RelayCommand]
    public void FindPrevious() => StepFind(-1);

    private void StepFind(int direction)
    {
        if (FindMatches.Count == 0)
        {
            return;
        }

        FindIndex = (FindIndex + direction + FindMatches.Count) % FindMatches.Count;
        FindMatchRequested?.Invoke(this, FindMatches[FindIndex]);
    }

    /// <summary>The shown text changed (another file, the full file, a fold): the matches follow it.</summary>
    internal void OnDocumentChanged(DiffDocument? document)
    {
        _document = document;
        if (FindQuery.Length > 0)
        {
            RunFind(keepPosition: true);
        }
    }

    /// <summary>Searches the shown text (diff or full file) with the chosen options, skipping card placeholders.</summary>
    private void RunFind(bool keepPosition)
    {
        string query = FindQuery;
        if (query.Length == 0 || _document is not { } diff)
        {
            FindError = null;
            FindMatches = [];
            FindIndex = -1;
            return;
        }

        SearchResult result = TextSearch.Search(diff, query, new SearchOptions(FindMatchCase, FindWholeWord, FindUseRegex));
        FindError = result.Error;
        List<FindMatch> matches = result.Matches.ToList();
        FindMatch? previous = CurrentFindMatch;
        FindMatches = matches;
        FindIndex = matches.Count == 0 ? -1
            : keepPosition && previous is not null ? Math.Max(0, matches.FindIndex(m => m.DocumentLine >= previous.DocumentLine))
            : 0;
        if (CurrentFindMatch is { } current)
        {
            FindMatchRequested?.Invoke(this, current);
        }
    }
}
