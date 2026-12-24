using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

/// <summary>
/// Ctrl+K: go to file, go to pull request, and every action with its shortcut. Type to filter;
/// "&gt;" lists actions only, "#" pull requests only and "@" symbols (Ctrl+T: the engine's
/// symbol search, debounced and cancelled as the query changes).
/// </summary>
public sealed partial class CommandPaletteViewModel : ObservableObject, IDisposable
{
    private const int MaxItems = 40;

    /// <summary>The prefix of the symbol mode (Ctrl+T types it).</summary>
    public const string SymbolPrefix = "@";

    /// <summary>How long typing rests before the engine is asked.</summary>
    public static readonly TimeSpan SymbolDelay = Services.Timings.SymbolSearchDebounce;

    private readonly Func<IEnumerable<PaletteItemViewModel>> _sources;
    private CancellationTokenSource? _symbolSearch;

    /// <summary>The engine's symbol search (set while a review is open), or null when there is none.</summary>
    public Func<string, CancellationToken, Task<(IReadOnlyList<PaletteItemViewModel> Items, string? Note)>>? SymbolSearch { get; set; }

    /// <summary>Symbol mode's state in words: "Searching…", "No symbols match.", or why there are no symbols.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSymbolNote))]
    public partial string? SymbolNote { get; private set; }

    public bool HasSymbolNote => SymbolNote is not null;

    public bool IsSymbolMode => Query.TrimStart().StartsWith(SymbolPrefix, StringComparison.Ordinal);

    /// <summary>The last symbol search (tests wait on it).</summary>
    public Task SymbolSearchTask { get; private set; } = Task.CompletedTask;

    /// <summary>Ctrl+T: opens the palette in symbol mode, keeping what was typed after the prefix.</summary>
    public void OpenSymbols()
    {
        string rest = IsSymbolMode ? Query.TrimStart()[1..] : "";
        Query = SymbolPrefix + rest;
        Open();
    }

    public CommandPaletteViewModel(Func<IEnumerable<PaletteItemViewModel>> sources)
    {
        _sources = sources;
    }

    public ObservableCollection<PaletteItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = "";

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial PaletteItemViewModel? Selected { get; private set; }

    public string Hint => IsSymbolMode ? "Symbols in this review · camel humps work (GIFP) · delete the @ for files and actions"
        : Query.StartsWith('>') ? "Actions · delete the > for files"
        : Query.StartsWith('#') ? "Pull requests · delete the # for files"
        : "Files, pull requests and actions · > actions · # pull requests · @ symbols (Ctrl+T)";

    partial void OnQueryChanged(string value)
    {
        IsOpen = true;
        Refresh();
    }

    partial void OnIsOpenChanged(bool value)
    {
        if (value)
        {
            Refresh();
        }
        else
        {
            // The items act on the review that was open: kept, they would keep it after it closes.
            Items.Clear();
            Select(null);
        }
    }

    public void Open()
    {
        IsOpen = true;
        Refresh();
    }

    [RelayCommand]
    public void Close()
    {
        _symbolSearch?.Cancel();
        SymbolNote = null;
        IsOpen = false;
        Query = "";
        IsOpen = false;
    }

    public void Refresh()
    {
        if (IsSymbolMode)
        {
            RefreshSymbols();
            return;
        }

        _symbolSearch?.Cancel();
        SymbolNote = null;
        string query = Query.Trim();
        PaletteItemKind? only = query.StartsWith('>') ? PaletteItemKind.Action : query.StartsWith('#') ? PaletteItemKind.PullRequest : (PaletteItemKind?)null;
        string text = only is null ? query : query[1..].Trim();
        List<PaletteItemViewModel> matches = _sources()
            .Where(i => only is null || i.Kind == only)
            .Select(i => (Item: i, Score: Score(i, text)))
            .Where(m => m.Score > 0)
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Item.Kind)
            .Take(text.Length == 0 ? int.MaxValue : MaxItems) // browsing lists everything, so the views follow the commands
            .Select(m => m.Item)
            .GroupBy(i => i.Kind)
            .SelectMany(g => g) // groups in the order of their best match, so the best match stays first
            .ToList();

        Items.Clear();
        foreach (PaletteItemViewModel item in matches)
        {
            Items.Add(item);
        }

        MarkGroups();
        Select(Items.FirstOrDefault());
        OnPropertyChanged(nameof(Hint));
    }

    /// <summary>Symbol mode: asks the engine once typing rests; a newer query cancels the older one.</summary>
    private void RefreshSymbols()
    {
        _symbolSearch?.Cancel();
        _symbolSearch?.Dispose();
        _symbolSearch = new CancellationTokenSource();
        CancellationToken token = _symbolSearch.Token;
        string text = Query.Trim()[1..].Trim();
        OnPropertyChanged(nameof(Hint));
        if (SymbolSearch is not { } search)
        {
            SetItems([]);
            SymbolNote = "Open a review to search its symbols.";
            return;
        }

        if (text.Length == 0)
        {
            SetItems([]);
            SymbolNote = "Type a type or member name.";
            return;
        }

        SymbolNote = "Searching…";
        SymbolSearchTask = SearchSymbolsAsync(search, text, token);
    }

    private async Task SearchSymbolsAsync(Func<string, CancellationToken, Task<(IReadOnlyList<PaletteItemViewModel> Items, string? Note)>> search, string text, CancellationToken token)
    {
        try
        {
            await Task.Delay(SymbolDelay, token).ConfigureAwait(true);
            (IReadOnlyList<PaletteItemViewModel>? items, string? note) = await search(text, token).ConfigureAwait(true);
            if (token.IsCancellationRequested)
            {
                return;
            }

            SetItems(items);
            SymbolNote = note ?? (items.Count == 0 ? $"No symbols match “{text}”." : null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private void SetItems(IEnumerable<PaletteItemViewModel> items)
    {
        Items.Clear();
        foreach (PaletteItemViewModel item in items.Take(MaxItems * 2))
        {
            Items.Add(item);
        }

        MarkGroups();
        Select(Items.FirstOrDefault());
    }

    /// <summary>Empty text keeps everything (commands for this screen, then views); otherwise prefix, word start, then subsequence.</summary>
    internal static int Score(PaletteItemViewModel item, string text)
    {
        if (text.Length == 0)
        {
            return item.Kind switch { PaletteItemKind.Action => 4, PaletteItemKind.View => 3, PaletteItemKind.PullRequest => 2, _ => 1 };
        }

        string title = item.Title;
        if (title.StartsWith(text, StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        int at = title.IndexOf(text, StringComparison.OrdinalIgnoreCase);
        if (at >= 0)
        {
            return at > 0 && !char.IsLetterOrDigit(title[at - 1]) ? 80 : 60;
        }

        if (item.Detail.Contains(text, StringComparison.OrdinalIgnoreCase))
        {
            return 40;
        }

        // Subsequence ("invexp" → "InvoiceExportService.cs").
        int position = 0;
        foreach (char c in title)
        {
            if (position < text.Length && char.ToLowerInvariant(c) == char.ToLowerInvariant(text[position]))
            {
                position++;
            }
        }

        return position == text.Length ? 20 : 0;
    }

    public void Move(int delta)
    {
        if (Items.Count == 0)
        {
            return;
        }

        int index = Selected is null ? -1 : Items.IndexOf(Selected);
        Select(Items[(index + delta + Items.Count) % Items.Count]);
    }

    private void Select(PaletteItemViewModel? item)
    {
        if (Selected is { } previous)
        {
            previous.IsSelected = false;
        }

        Selected = item;
        if (item is not null)
        {
            item.IsSelected = true;
        }
    }

    [RelayCommand]
    public async Task RunAsync(PaletteItemViewModel? item)
    {
        item ??= Selected;
        if (item is null)
        {
            return;
        }

        Close();
        await item.RunAsync().ConfigureAwait(true);
    }

    public void Dispose() => _symbolSearch?.Dispose();

    /// <summary>The first item of each kind carries the group header ("Views", "Files", "Commands"…).</summary>
    private void MarkGroups()
    {
        PaletteItemKind? previous = null;
        foreach (PaletteItemViewModel item in Items)
        {
            item.StartsGroup = item.Kind != previous;
            previous = item.Kind;
        }
    }
}
