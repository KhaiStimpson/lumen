using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

/// <summary>A small keyboard-driven list near the code: arrows move, Enter runs, Esc closes.</summary>
public sealed partial class CodeListViewModel : ObservableObject
{
    private readonly Action<CodeListViewModel> _close;

    public CodeListViewModel(string title, IEnumerable<CodeListItem> items, Action<CodeListViewModel> close)
    {
        Title = title;
        _close = close;
        foreach (CodeListItem item in items)
        {
            Items.Add(item);
        }

        Select(Items.FirstOrDefault(i => i.IsEnabled));
    }

    public string Title { get; }

    public bool HasTitle => Title.Length > 0;

    public ObservableCollection<CodeListItem> Items { get; } = [];

    [ObservableProperty]
    public partial CodeListItem? Selected { get; private set; }

    public void Move(int delta)
    {
        List<CodeListItem> enabled = Items.Where(i => i.IsEnabled).ToList();
        if (enabled.Count == 0)
        {
            return;
        }

        int index = Selected is null ? -1 : enabled.IndexOf(Selected);
        Select(enabled[((index + delta) % enabled.Count + enabled.Count) % enabled.Count]);
    }

    private void Select(CodeListItem? item)
    {
        Selected?.IsSelected = false;
        Selected = item;
        item?.IsSelected = true;
    }

    /// <summary>Runs a row (the selected one by default), closing the list first.</summary>
    [RelayCommand]
    public async Task RunAsync(CodeListItem? item)
    {
        item ??= Selected;
        if (item is not { IsEnabled: true })
        {
            return;
        }

        _close(this);
        await item.RunAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public void Close() => _close(this);
}
