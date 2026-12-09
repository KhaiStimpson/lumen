using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

/// <summary>A section of the Comments page: a state, a reviewer (with what they wrote) or a file.</summary>
public sealed partial class FeedbackGroupViewModel : ObservableObject
{
    public FeedbackGroupViewModel(string key, string title, IReadOnlyList<FeedbackItemViewModel> items, bool collapsed)
    {
        Key = key;
        Title = title;
        Items = items;
        IsCollapsed = collapsed;
    }

    public string Key { get; }

    public string Title { get; }

    public IReadOnlyList<FeedbackItemViewModel> Items { get; }

    public int Count => Items.Count;

    /// <summary>"4 · J / K to move", "2 · you replied last", "5 · collapsed".</summary>
    public string Hint { get; init; } = "";

    public string CountLabel => IsCollapsed
        ? string.Create(CultureInfo.InvariantCulture, $"{Count} · collapsed")
        : Hint.Length > 0 ? string.Create(CultureInfo.InvariantCulture, $"{Count} · {Hint}") : Count.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountLabel), nameof(IsOpen), nameof(ShowsBody), nameof(SettledText))]
    public partial bool IsCollapsed { get; set; }

    public bool IsOpen => !IsCollapsed;

    public bool IsEmpty => Count == 0 && ResolvedItems.Count == 0;

    // By reviewer: the review as a whole ----------------------------------------------------------------------

    public bool IsReviewer { get; init; }

    public bool IsPlain => !IsReviewer;

    public string Initial => Title.Length == 0 ? "?" : Title[..1].ToUpperInvariant();

    public string VerdictText { get; init; } = "";

    public bool HasVerdict => VerdictText.Length > 0;

    public bool IsChangesRequested { get; init; }

    public bool IsApproved { get; init; }

    /// <summary>The summary they wrote with their latest review.</summary>
    public string Body { get; init; } = "";

    public bool HasBody => Body.Trim().Length > 0;

    public bool ShowsBody => HasBody && !IsCollapsed;

    public bool IsPlainVerdict => HasVerdict && !IsApproved && !IsChangesRequested;

    /// <summary>"2 hours ago · reviewed 3f2a1c0 · 3 commits behind head".</summary>
    public string Meta { get; init; } = "";

    /// <summary>"2 of 6 settled".</summary>
    public string SettledLabel { get; init; } = "";

    public string SettledText => IsCollapsed ? SettledLabel + " · collapsed" : SettledLabel;

    /// <summary>Their resolved threads, behind a "2 resolved" row.</summary>
    public IReadOnlyList<FeedbackItemViewModel> ResolvedItems { get; init; } = [];

    public bool HasResolved => ResolvedItems.Count > 0;

    public string ResolvedLabel => string.Create(CultureInfo.InvariantCulture, $"{ResolvedItems.Count} resolved");

    [ObservableProperty]
    public partial bool IsResolvedShown { get; set; }

    [RelayCommand]
    private void Toggle() => IsCollapsed = !IsCollapsed;

    [RelayCommand]
    private void ToggleResolved() => IsResolvedShown = !IsResolvedShown;
}
