using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

public sealed partial class InboxGroupViewModel(string title, string countLabel, string hint, bool isCollapsed, Action<InboxGroupViewModel> toggle)
{
    public string Title => title;

    public string CountLabel => countLabel;

    public string Hint => hint;

    public bool HasHint => hint.Length > 0;

    public bool IsCollapsed => isCollapsed;

    public string Chevron => isCollapsed ? "▸" : "▾";

    [RelayCommand]
    private void Toggle() => toggle(this);
}
