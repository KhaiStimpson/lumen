using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

/// <summary>The right pane: open or closed, and its tab (the Dossier, or the Review tab on a pull request).</summary>
public sealed partial class PullRequestViewModel
{
    /// <summary>The tab the right pane shows. Without posting (a local branch) there is only the Dossier.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDossierTab), nameof(IsReviewTab), nameof(IsTrayOpen))]
    public partial PaneTab PaneTab { get; set; }

    public bool IsDossierTab => PaneTab == PaneTab.Dossier || !CanPost;

    public bool IsReviewTab => PaneTab == PaneTab.Review && CanPost;

    /// <summary>Collapsible; the view starts it closed below about 1400px wide. Flags stay reachable from the slice header.</summary>
    [ObservableProperty]
    public partial bool IsRightPaneOpen { get; set; } = true;

    [RelayCommand]
    public void ToggleRightPane() => IsRightPaneOpen = !IsRightPaneOpen;

    partial void OnIsRightPaneOpenChanged(bool value) => OnPropertyChanged(nameof(IsTrayOpen));

    /// <summary>The Review tab shows fresh quotes and checks each time it opens.</summary>
    partial void OnPaneTabChanged(PaneTab value)
    {
        if (value == PaneTab.Review)
        {
            RefreshReviewPane();
        }
    }

    /// <summary>D: the Dossier tab (opening the pane if it is closed).</summary>
    [RelayCommand]
    public void ShowDossier()
    {
        IsRightPaneOpen = true;
        PaneTab = PaneTab.Dossier;
    }

    /// <summary>The Review tab (opening the pane if it is closed).</summary>
    [RelayCommand]
    public void ShowReview()
    {
        if (CanPost)
        {
            IsTrayOpen = true;
        }
    }
}
