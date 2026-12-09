using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>Which results the references panel lists.</summary>
public enum ReferenceFilter
{
    All,
    InChange,
    Outside,
}

/// <summary>Usage kinds in words, as the results panel writes them.</summary>
public static class UsageLabels
{
    public static string For(SymbolUsage usage) => usage.Kind switch
    {
        UsageKind.Definition => "definition",
        UsageKind.Reference => "reference",
        UsageKind.Implementation => "implementation",
        UsageKind.Override => "override",
        UsageKind.Derived => "derived type",
        UsageKind.Base => "base",
        UsageKind.Call => "call",
        UsageKind.Render => "renders",
        UsageKind.Request when Says(usage, " calls ") => "calls",
        UsageKind.Request when Says(usage, " posts ") => "posts to",
        UsageKind.Request when Says(usage, "link") || Says(usage, "redirect") => "links to",
        UsageKind.Request => "requests",
        UsageKind.ViewModel => "model of",
        UsageKind.TagHelper => "used as tag helper",
        UsageKind.Selector => "selects",
        UsageKind.Load => "loads",
        UsageKind.Markup => "used in markup",
        _ => "reference",
    };

    private static bool Says(SymbolUsage usage, string words) => usage.Enclosing.Contains(words, StringComparison.OrdinalIgnoreCase);

    /// <summary>"reference" / "references", "implementation"…, by what was searched for.</summary>
    public static string Noun(UsageSearch search, int count) => (search, count == 1) switch
    {
        (UsageSearch.Implementations, true) => "implementation",
        (UsageSearch.Implementations, false) => "implementations",
        (UsageSearch.Callers, true) => "call site",
        (UsageSearch.Callers, false) => "call sites",
        (UsageSearch.Bases, true) => "base",
        (UsageSearch.Bases, false) => "bases",
        (_, true) => "reference",
        _ => "references",
    };

    /// <summary>The panel's heading: "References", "Implementations", "Callers", "Bases".</summary>
    public static string Heading(UsageSearch search) => search switch
    {
        UsageSearch.Implementations => "Implementations",
        UsageSearch.Callers => "Callers",
        UsageSearch.Bases => "Bases",
        _ => "References",
    };
}

/// <summary>One result: where it is, the line with the name emphasised, what kind of use it is and the member around it.</summary>
public sealed partial class ReferenceRowViewModel : ObservableObject
{
    public ReferenceRowViewModel(SymbolUsage usage)
    {
        Usage = usage;
        SymbolLocation location = usage.Location ?? new SymbolLocation();
        Location = location;
        KindLabel = UsageLabels.For(usage);
        Enclosing = usage.Enclosing;
        (Before, Name, After) = Split(location.LineText, location.Column, location.Length);
        if (usage.InMetadata)
        {
            Name = location.SymbolName;
            Before = "";
            After = usage.Assembly.Length > 0 ? $"  ({usage.Assembly})" : "";
        }
    }

    public SymbolUsage Usage { get; }

    public SymbolLocation Location { get; }

    public string Path => Location.Path;

    public int Line => Location.Line;

    public string LineLabel => Line > 0 ? Line.ToString(CultureInfo.InvariantCulture) : "";

    public bool InChange => Location.InChange;

    /// <summary>The line text before the name (leading indentation removed), the name, and the rest.</summary>
    public string Before { get; }

    public string Name { get; }

    public string After { get; }

    /// <summary>"reference", "call", "renders", "posts to"…</summary>
    public string KindLabel { get; }

    public bool IsDefinition => Usage.Kind == UsageKind.Definition;

    /// <summary>The member the use sits in, or for markup the link's reason in words.</summary>
    public string Enclosing { get; }

    public bool HasEnclosing => Enclosing.Length > 0;

    /// <summary>"changed line" when this change adds or edits the line.</summary>
    public bool OnChangedLine => Location.OnChangedLine;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>What a screen reader (and the tooltip) says for the row.</summary>
    public string Description => string.Create(CultureInfo.InvariantCulture, $"{KindLabel}, line {Line}{(HasEnclosing ? $", in {Enclosing}" : "")}");

    private static (string Before, string Name, string After) Split(string text, int column, int length)
    {
        int start = 0;
        while (start < text.Length && start < column && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        if (column < start || column > text.Length)
        {
            return (text.Trim(), "", "");
        }

        int end = Math.Min(text.Length, column + Math.Max(0, length));
        return (text[start..column], text[column..end], text[end..].TrimEnd());
    }
}

/// <summary>A file's results, with whether the file is part of this change in words.</summary>
public sealed class ReferenceGroupViewModel(string path, bool inChange, bool inMetadata, IReadOnlyList<ReferenceRowViewModel> rows)
{
    public string Path { get; } = path;

    public string FileName => Path.Length == 0 ? "Framework or package assemblies" : Path[(Path.LastIndexOf('/') + 1)..];

    public string Directory => Path.LastIndexOf('/') is var slash and > 0 ? Path[..slash] : "";

    public bool InChange { get; } = inChange;

    public bool InMetadata { get; } = inMetadata;

    /// <summary>Said in words, never only by colour.</summary>
    public string ChangeLabel => InMetadata ? "no source" : InChange ? "in this change" : "outside this change";

    public IReadOnlyList<ReferenceRowViewModel> Rows { get; } = rows;

    public string CountLabel => Rows.Count.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The results panel: Find all references, and Go to implementation, Callers and Bases when
/// they find more than one place. Results stream in while the engine searches ("searched X of Y files", cancellable);
/// the final list replaces the streamed one. Grouped by file, changed files first; filter all / in this change / outside.
/// </summary>
public sealed partial class ReferencesViewModel : ObservableObject, IDisposable
{
    private readonly List<SymbolUsage> _streamed = [];
    private readonly Func<ReferenceRowViewModel, Task> _open;
    private readonly Action<ReferencesViewModel> _close;
    private readonly CancellationTokenSource _search;
    private List<SymbolUsage>? _final;
    private bool _moved;

    public ReferencesViewModel(UsageSearch search, string subject, Func<ReferenceRowViewModel, Task> open, Action<ReferencesViewModel> close, CancellationToken lifetime)
    {
        Search = search;
        Symbol = subject;
        _open = open;
        _close = close;
        _search = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
    }

    public UsageSearch Search { get; }

    public string Heading => UsageLabels.Heading(Search);

    /// <summary>Cancelled by the panel's Cancel, a new search or closing the panel.</summary>
    public CancellationToken Token => _search.Token;

    /// <summary>The searched symbol's signature (the name at the caret until the engine says).</summary>
    [ObservableProperty]
    public partial string Symbol { get; private set; }

    [ObservableProperty]
    public partial CodeSymbolKind SymbolKind { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressLabel), nameof(Summary), nameof(IsStreamed))]
    public partial bool IsSearching { get; private set; } = true;

    /// <summary>Why there are no results ("Nothing to go to here.", the engine's reason), or that the search was stopped.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressLabel))]
    public partial int Searched { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressLabel))]
    public partial int Total { get; private set; }

    /// <summary>"Searching… searched 12 of 67 files" while the engine works.</summary>
    public string ProgressLabel => !IsSearching ? ""
        : Total > 0 ? string.Create(CultureInfo.InvariantCulture, $"Searching… searched {Searched} of {Total} files")
        : "Searching…";

    /// <summary>The list shows streamed results (not yet the final, de-duplicated list).</summary>
    public bool IsStreamed => _final is null && Rows.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAll), nameof(IsInChangeOnly), nameof(IsOutsideOnly))]
    public partial ReferenceFilter Filter { get; set; }

    public bool IsAll
    {
        get => Filter == ReferenceFilter.All;
        set
        {
            if (value)
            {
                Filter = ReferenceFilter.All;
            }
        }
    }

    public bool IsInChangeOnly
    {
        get => Filter == ReferenceFilter.InChange;
        set
        {
            if (value)
            {
                Filter = ReferenceFilter.InChange;
            }
        }
    }

    public bool IsOutsideOnly
    {
        get => Filter == ReferenceFilter.Outside;
        set
        {
            if (value)
            {
                Filter = ReferenceFilter.Outside;
            }
        }
    }

    /// <summary>Every result, in order (definitions first, then changed files, then by path and line).</summary>
    public List<ReferenceRowViewModel> Rows { get; private set; } = [];

    /// <summary>The filtered results by file: what the panel lists.</summary>
    public ObservableCollection<ReferenceGroupViewModel> Groups { get; } = [];

    /// <summary>The filtered results in list order, for the keys.</summary>
    public IReadOnlyList<ReferenceRowViewModel> Visible { get; private set; } = [];

    [ObservableProperty]
    public partial ReferenceRowViewModel? Selected { get; private set; }

    /// <summary>The result last opened (F8 steps from it; opening it again doesn't add to history).</summary>
    public ReferenceRowViewModel? Opened { get; private set; }

    /// <summary>Results counted in the summary (a reference search leaves out the definitions).</summary>
    private IEnumerable<ReferenceRowViewModel> Counted => Search == UsageSearch.References ? Rows.Where(r => !r.IsDefinition) : Rows;

    public int Count => Counted.Count();

    public int OutsideCount => Counted.Count(r => !r.InChange);

    public int InChangeCount => Counted.Count(r => r.InChange);

    /// <summary>"12 references, 3 outside this change".</summary>
    public string Summary => Rows.Count == 0 && IsSearching ? ""
        : string.Create(CultureInfo.InvariantCulture, $"{Count} {UsageLabels.Noun(Search, Count)}, {OutsideCount} outside this change");

    public string AllLabel => string.Create(CultureInfo.InvariantCulture, $"All {Rows.Count}");

    public string InChangeLabel => string.Create(CultureInfo.InvariantCulture, $"In this change {Rows.Count(r => r.InChange)}");

    public string OutsideLabel => string.Create(CultureInfo.InvariantCulture, $"Outside {Rows.Count(r => !r.InChange)}");

    public bool IsEmpty => !IsSearching && Rows.Count == 0;

    /// <summary>What an empty filter says.</summary>
    public string EmptyLabel => Rows.Count == 0
        ? Message ?? $"No {UsageLabels.Noun(Search, 0)} found."
        : Filter == ReferenceFilter.InChange ? "None in this change." : "None outside this change.";

    public bool ShowsEmpty => !IsSearching && Visible.Count == 0;

    partial void OnFilterChanged(ReferenceFilter value) => Rebuild();

    /// <summary>One message of the FindUsages stream: the header, a batch of results, or the final list.</summary>
    public void Apply(UsagesUpdate update)
    {
        if (update.Symbol.Length > 0)
        {
            Symbol = update.Symbol;
            SymbolKind = update.SymbolKind;
        }

        if (update.Status != SymbolStatus.Ready)
        {
            Message = update.StatusMessage.Length > 0 ? update.StatusMessage
                : update.Status == SymbolStatus.NoSymbol ? "Nothing to search for here." : "Symbols aren't available.";
        }

        if (update.TotalDocuments > 0)
        {
            Total = update.TotalDocuments;
            Searched = update.SearchedDocuments;
        }

        _streamed.AddRange(update.Usages);
        if (update.Done)
        {
            _final = [.. update.FinalUsages];
            IsSearching = false;
        }

        Rebuild();

        // The final list leads with the definitions: unless the reader has moved, the selection starts there.
        if (update.Done && !_moved && Opened is null)
        {
            Select(Visible.Count > 0 ? Visible[0] : null);
        }
    }

    /// <summary>The search stopped early (Cancel, or the engine failed): what streamed stays, with why in words.</summary>
    public void Stop(string message)
    {
        if (!IsSearching)
        {
            return;
        }

        IsSearching = false;
        Message = message;
        Rebuild();
    }

    [RelayCommand]
    public void Cancel()
    {
        if (IsSearching)
        {
            _search.Cancel();
            Stop(string.Create(CultureInfo.InvariantCulture, $"Stopped: showing the {_streamed.Count} found so far."));
        }
    }

    [RelayCommand]
    public void Close()
    {
        _search.Cancel();
        _close(this);
    }

    private void Rebuild()
    {
        IEnumerable<SymbolUsage> usages = _final ?? (IEnumerable<SymbolUsage>)_streamed;
        SymbolLocation? keepSelected = Selected?.Location;
        SymbolLocation? keepOpened = Opened?.Location;
        Rows = [.. usages
            .Select(u => new ReferenceRowViewModel(u))
            .OrderBy(r => r.IsDefinition ? 0 : 1)
            .ThenBy(r => r.Usage.InMetadata ? 2 : r.InChange ? 0 : 1)
            .ThenBy(r => r.Path, StringComparer.Ordinal)
            .ThenBy(r => r.Line)
            .ThenBy(r => r.Location.Column)];
        List<ReferenceRowViewModel> visible = Rows.Where(r => Filter switch
        {
            ReferenceFilter.InChange => r.InChange,
            ReferenceFilter.Outside => !r.InChange,
            _ => true,
        }).ToList();

        // Grouped by file, in the order the rows came: definitions' files first, then changed files, then the rest.
        Groups.Clear();
        foreach (IGrouping<string, ReferenceRowViewModel> group in visible.GroupBy(r => r.Path))
        {
            ReferenceRowViewModel first = group.First();
            Groups.Add(new ReferenceGroupViewModel(group.Key, first.InChange, first.Usage.InMetadata, [.. group]));
        }

        Visible = [.. Groups.SelectMany(g => g.Rows)];
        Opened = Find(keepOpened);
        Select(Find(keepSelected) ?? (Visible.Count > 0 ? Visible[0] : null));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(IsStreamed));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(OutsideCount));
        OnPropertyChanged(nameof(AllLabel));
        OnPropertyChanged(nameof(InChangeLabel));
        OnPropertyChanged(nameof(OutsideLabel));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyLabel));
        OnPropertyChanged(nameof(ShowsEmpty));
    }

    private ReferenceRowViewModel? Find(SymbolLocation? location) =>
        location is null ? null : Visible.FirstOrDefault(r => r.Path == location.Path && r.Line == location.Line && r.Location.Column == location.Column);

    private void Select(ReferenceRowViewModel? row)
    {
        Selected?.IsSelected = false;
        Selected = row;
        row?.IsSelected = true;
    }

    /// <summary>Arrows: moves the selection, without going anywhere.</summary>
    public void Move(int delta)
    {
        if (Visible.Count == 0)
        {
            return;
        }

        _moved = true;
        int index = Selected is null ? -1 : IndexOf(Selected);
        Select(Visible[Math.Clamp(index + delta, 0, Visible.Count - 1)]);
    }

    private int IndexOf(ReferenceRowViewModel row)
    {
        for (int i = 0; i < Visible.Count; i++)
        {
            if (ReferenceEquals(Visible[i], row))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Enter or a click: goes to the result; the panel stays open.</summary>
    [RelayCommand]
    public async Task OpenAsync(ReferenceRowViewModel? row)
    {
        row ??= Selected;
        if (row is null)
        {
            return;
        }

        Select(row);
        await _open(row).ConfigureAwait(true);
        Opened = row;
    }

    /// <summary>F8 / Shift+F8: the next or previous result after the one last opened, wrapping, and goes there.</summary>
    public async Task StepAsync(int direction)
    {
        if (Visible.Count == 0)
        {
            return;
        }

        int from = Opened is { } opened && IndexOf(opened) is var at and >= 0 ? at
            : Selected is { } selected && IndexOf(selected) is var s and >= 0 ? s - direction
            : direction > 0 ? -1 : Visible.Count;
        int next = ((from + direction) % Visible.Count + Visible.Count) % Visible.Count;
        await OpenAsync(Visible[next]).ConfigureAwait(true);
    }

    public void Dispose() => _search.Dispose();
}
