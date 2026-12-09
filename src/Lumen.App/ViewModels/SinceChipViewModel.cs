using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.ViewModels;

/// <summary>A base to compare the head with: a reviewer's latest review, or the viewer's own.</summary>
public sealed partial class SinceChipViewModel(string login, string label, string baseSha) : ObservableObject
{
    public string Login { get; } = login;

    public string Label { get; } = label;

    public string BaseSha { get; } = baseSha;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
