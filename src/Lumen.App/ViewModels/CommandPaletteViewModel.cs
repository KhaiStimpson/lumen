using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

public enum PaletteItemKind
{
    File,
    PullRequest,
    Action,
    Symbol,
}

public sealed partial class PaletteItemViewModel(PaletteItemKind kind, string title, string detail, string shortcut, Func<Task> run) : ObservableObject
{
    public PaletteItemKind Kind { get; } = kind;

    public string Title { get; } = title;

    public string Detail { get; } = detail;

    /// <summary>The key that does the same thing without the palette, e.g. "J" or "Ctrl+F".</summary>
    public string Shortcut { get; } = shortcut;

    public bool HasShortcut => Shortcut.Length > 0;

    public string KindLabel => KindText ?? Kind switch
    {
        PaletteItemKind.File => "File",
        PaletteItemKind.PullRequest => "Pull request",
        PaletteItemKind.Symbol => "Symbol",
        _ => "Action",
    };

    /// <summary>A symbol's kind in words ("method", "class"), in place of the item kind.</summary>
    public string? KindText { get; init; }

    /// <summary>"in this change" and the like, written as a pill.</summary>
    public string Tag { get; init; } = "";

    public bool HasTag => Tag.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public Task RunAsync() => run();
}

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
    public static readonly TimeSpan SymbolDelay = TimeSpan.FromMilliseconds(150);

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

    public bool HasItems => Items.Count > 0;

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
            .Take(MaxItems)
            .Select(m => m.Item)
            .ToList();

        Items.Clear();
        foreach (PaletteItemViewModel item in matches)
        {
            Items.Add(item);
        }

        Select(Items.FirstOrDefault());
        OnPropertyChanged(nameof(HasItems));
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

        Select(Items.FirstOrDefault());
        OnPropertyChanged(nameof(HasItems));
    }

    /// <summary>Empty text keeps everything (actions first); otherwise prefix, word start, then subsequence.</summary>
    internal static int Score(PaletteItemViewModel item, string text)
    {
        if (text.Length == 0)
        {
            return item.Kind == PaletteItemKind.Action ? 3 : item.Kind == PaletteItemKind.PullRequest ? 2 : 1;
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
}
