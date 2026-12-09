using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Google.Protobuf.Collections;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>The right pane's two tabs.</summary>
public enum PaneTab
{
    /// <summary>What the member at the caret touches, and comments on it.</summary>
    Dossier,

    /// <summary>Every pending comment, what's still open, and Submit.</summary>
    Review,
}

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
