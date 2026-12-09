using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.ViewModels;

/// <summary>A reviewer the author may ask to look again (the Replies tab's re-request choices).</summary>
public sealed partial class RerequestChoiceViewModel(string login) : ObservableObject
{
    public string Login { get; } = login;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}
