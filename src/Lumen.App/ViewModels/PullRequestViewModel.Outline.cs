using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One type or member in the file outline.</summary>
public sealed partial class OutlineEntryViewModel(OutlineItem item) : ObservableObject
{
    public OutlineItem Item { get; } = item;

    public string Name => Item.Name;

    /// <summary>"LoadRowsAsync(InvoiceExportRequest, CancellationToken)", or the name when there is nothing more to say.</summary>
    public string Detail => Item.Detail.Length > 0 ? Item.Detail : Item.Name;

    public string KindLabel => OutlineKinds.Label(Item.Kind);

    public int Depth => Item.Depth;

    /// <summary>Nested members sit to the right of their type.</summary>
    public Avalonia.Thickness Indent => new(Math.Min(Item.Depth, 6) * 14, 0, 0, 0);

    public bool IsChanged => Item.Changed;

    public string LineLabel => Item.Line.ToString(CultureInfo.InvariantCulture);

    /// <summary>The member the reader is in (follows the scroll and the caret).</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>Kinds in words for the outline and the symbol search.</summary>
public static class OutlineKinds
{
    public static string Label(CodeSymbolKind kind) => kind switch
    {
        CodeSymbolKind.Class => "class",
        CodeSymbolKind.Struct => "struct",
        CodeSymbolKind.Interface => "interface",
        CodeSymbolKind.Enum => "enum",
        CodeSymbolKind.Record => "record",
        CodeSymbolKind.RecordStruct => "record struct",
        CodeSymbolKind.Delegate => "delegate",
        CodeSymbolKind.Method => "method",
        CodeSymbolKind.Constructor => "constructor",
        CodeSymbolKind.Destructor => "finalizer",
        CodeSymbolKind.Property => "property",
        CodeSymbolKind.Indexer => "indexer",
        CodeSymbolKind.Field => "field",
        CodeSymbolKind.Constant => "constant",
        CodeSymbolKind.Event => "event",
        CodeSymbolKind.EnumMember => "enum member",
        CodeSymbolKind.Operator => "operator",
        CodeSymbolKind.LocalFunction => "local function",
        CodeSymbolKind.File => "file",
        CodeSymbolKind.Element => "element",
        CodeSymbolKind.StyleRule => "rule",
        CodeSymbolKind.Section => "section",
        CodeSymbolKind.Namespace => "namespace",
        _ => "symbol",
    };
}

/// <summary>
/// The file outline: the shown file's types and members from the engine's outline, changed
/// ones marked, filtered by typing, the member under the reader highlighted; Enter or a click goes there.
/// </summary>
public sealed partial class FileOutlineViewModel : ObservableObject
{
    private readonly Func<OutlineEntryViewModel, Task> _open;
    private readonly Action<FileOutlineViewModel> _close;

    public FileOutlineViewModel(string path, IEnumerable<OutlineItem> items, OutlineItem? current, Func<OutlineEntryViewModel, Task> open, Action<FileOutlineViewModel> close)
    {
        Path = path;
        _open = open;
        _close = close;
        All = [.. items.Select(i => new OutlineEntryViewModel(i))];
        SetCurrent(current);
        Refresh();
        Select(Items.FirstOrDefault(i => i.IsCurrent) ?? Items.FirstOrDefault());
    }

    public string Path { get; }

    public string Title => string.Create(CultureInfo.InvariantCulture, $"Outline · {Path[(Path.LastIndexOf('/') + 1)..]}");

    public IReadOnlyList<OutlineEntryViewModel> All { get; }

    public ObservableCollection<OutlineEntryViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string Filter { get; set; } = "";

    [ObservableProperty]
    public partial OutlineEntryViewModel? Selected { get; private set; }

    public int ChangedCount => All.Count(i => i.IsChanged);

    public string Summary => string.Create(CultureInfo.InvariantCulture, $"{All.Count} {(All.Count == 1 ? "item" : "items")}, {ChangedCount} changed");

    public bool IsEmpty => Items.Count == 0;

    public string EmptyLabel => All.Count == 0 ? "No types or members in this file." : "Nothing matches.";

    partial void OnFilterChanged(string value)
    {
        Refresh();
        Select(Items.FirstOrDefault());
    }

    /// <summary>Marks the member the reader is in.</summary>
    public void SetCurrent(OutlineItem? current)
    {
        foreach (OutlineEntryViewModel entry in All)
        {
            entry.IsCurrent = current is not null && entry.Item.Line == current.Line && entry.Item.Column == current.Column && entry.Item.Name == current.Name;
        }
    }

    private void Refresh()
    {
        string text = Filter.Trim();
        Items.Clear();
        foreach (OutlineEntryViewModel entry in All.Where(e => text.Length == 0 || Matches(e, text)))
        {
            Items.Add(entry);
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyLabel));
    }

    /// <summary>Case-insensitive substring of the name or its detail, or the name's capitals ("GIFP").</summary>
    internal static bool Matches(OutlineEntryViewModel entry, string text) =>
        entry.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
        || entry.Detail.Contains(text, StringComparison.OrdinalIgnoreCase)
        || string.Concat(entry.Name.Where(char.IsUpper)).StartsWith(text, StringComparison.Ordinal);

    public void Move(int delta)
    {
        if (Items.Count == 0)
        {
            return;
        }

        int index = Selected is null ? -1 : Items.IndexOf(Selected);
        Select(Items[Math.Clamp(index + delta, 0, Items.Count - 1)]);
    }

    private void Select(OutlineEntryViewModel? entry)
    {
        Selected?.IsSelected = false;
        Selected = entry;
        entry?.IsSelected = true;
    }

    [RelayCommand]
    public async Task OpenAsync(OutlineEntryViewModel? entry)
    {
        entry ??= Selected;
        if (entry is null)
        {
            return;
        }

        _close(this);
        await _open(entry).ConfigureAwait(true);
    }

    [RelayCommand]
    public void Close() => _close(this);
}

/// <summary>
/// The file outline and the "you are here" member: the view reports the head line the reader
/// is on; the outline's current member follows it, and the header's outline button names it.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private int _readingLine;

    /// <summary>The open outline list, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOutlineOpen))]
    public partial FileOutlineViewModel? Outline { get; private set; }

    public bool IsOutlineOpen => Outline is not null;

    /// <summary>The innermost type or member around the reading line, or null outside any.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentMemberLabel))]
    public partial OutlineItem? CurrentMember { get; private set; }

    /// <summary>"InvoiceService › GetInvoicesForPeriodAsync" for the outline button; "Outline" outside any member.</summary>
    public string CurrentMemberLabel
    {
        get
        {
            if (CurrentMember is not { } member || OutlineItems() is not { } items)
            {
                return "Outline";
            }

            IEnumerable<string> chain = items.Where(i => i.Line <= member.Line && i.EndLine >= member.EndLine && i.Depth < member.Depth).OrderBy(i => i.Depth).Select(i => i.Name).Append(member.Name);
            return string.Join(" › ", chain);
        }
    }

    partial void OnCurrentMemberChanged(OutlineItem? value) => Dossier.UpdateDossier();

    /// <summary>The side the shown file's outline is read from: a base-side source view's own, else the head's.</summary>
    internal CodeSide OutlineSide => Source is { Side: LineSide.Left } ? CodeSide.Base : CodeSide.Head;

    /// <summary>The shown file's outline (types and members), or null while it loads or when the file has none.</summary>
    internal Google.Protobuf.Collections.RepeatedField<OutlineItem>? OutlineItems() =>
        ShownPath is { } path && CurrentSymbols.Path == path && CurrentSymbols.For(OutlineSide == CodeSide.Base ? LineSide.Left : LineSide.Right) is { Status: SymbolStatus.Ready } symbols
            ? symbols.Outline
            : null;

    /// <summary>The view says which line (on the outline's side) the reader is on: the caret when it is on screen, else the top line.</summary>
    public void SetReadingLine(int line)
    {
        _readingLine = line;
        UpdateCurrentMember();
    }

    private void UpdateCurrentMember()
    {
        OutlineItem? current = OutlineItems() is { } items && _readingLine > 0
            ? items.Where(i => i.Line <= _readingLine && i.EndLine >= _readingLine).OrderByDescending(i => i.Depth).ThenByDescending(i => i.Line).FirstOrDefault()
            : null;
        if (!Equals(current, CurrentMember))
        {
            CurrentMember = current;
            Outline?.SetCurrent(current);
        }
    }

    /// <summary>Ctrl+F2 (Visual Studio's navigation bar) or the header's outline button: opens or closes the list.</summary>
    [RelayCommand]
    public void ToggleOutline()
    {
        if (Outline is not null)
        {
            CloseOutline();
            return;
        }

        OpenOutline();
    }

    public void OpenOutline()
    {
        if (ShownPath is not { } path)
        {
            return;
        }

        if (OutlineItems() is not { } items)
        {
            FileSymbols? side = CurrentSymbols.Path == path ? CurrentSymbols.For(OutlineSide == CodeSide.Base ? LineSide.Left : LineSide.Right) : null;
            Toast = side is null ? "The outline appears once this file's symbols have loaded." : $"No outline: {Reason(side)}";
            return;
        }

        HideHover();
        CloseCodeLists();
        Outline = new FileOutlineViewModel(path, items, CurrentMember, GoToOutlineEntryAsync, list => { if (Outline == list) { Outline = null; } });
    }

    public void CloseOutline() => Outline = null;

    private Task GoToOutlineEntryAsync(OutlineEntryViewModel entry)
    {
        if (ShownPath is not { } path)
        {
            return Task.CompletedTask;
        }

        OutlineItem item = entry.Item;
        return NavigateToAsync(new SymbolLocation
        {
            Path = path,
            Side = OutlineSide,
            Line = item.Line,
            Column = item.Column,
            Length = item.Length,
            SymbolName = item.Name,
            SymbolKind = item.Kind,
            InChange = !IsSourceView,
        });
    }

    partial void OnCurrentSymbolsChanged(Diff.Symbols.CodeSymbols value)
    {
        UpdateCurrentMember();
        OnPropertyChanged(nameof(CurrentMemberLabel));
        Dossier.RefreshDossierSignature();
        OnLensSymbolsChanged(value);
    }

    private void ResetOutline()
    {
        Outline = null;
        CurrentMember = null;
        _readingLine = 0;
    }
}
