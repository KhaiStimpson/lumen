using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

public sealed partial class FacetViewModel(string key, string title, Action<FacetViewModel> refresh, Action<string, string> toggle) : ObservableObject
{
    public string Key => key;

    public string Title => title;

    public ObservableCollection<FacetOptionViewModel> Options { get; } = [];

    [ObservableProperty]
    public partial bool IsActive { get; private set; }

    /// <summary>"shop", or "2" when several values are chosen.</summary>
    [ObservableProperty]
    public partial string ValueLabel { get; private set; } = "";

    public void Update(InboxQuery query)
    {
        QueryTerm? term = query.Terms.FirstOrDefault(t => t.Key == Key && !t.Negated && !t.IsEmpty);
        IsActive = term is not null;
        ValueLabel = term is null ? "" : term.Values.Count == 1 ? term.Values[0] : term.Values.Count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Called when the menu opens.</summary>
    [RelayCommand]
    public void Refresh() => refresh(this);

    internal void Toggle(string value) => toggle(Key, value);
}
