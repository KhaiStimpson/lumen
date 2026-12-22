using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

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

    public string Title => string.Create(CultureInfo.InvariantCulture, $"Outline · {PathNames.FileName(Path)}");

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
