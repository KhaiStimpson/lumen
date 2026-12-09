using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

public sealed partial class SuggestionViewModel(QuerySuggestion suggestion, Action<SuggestionViewModel> accept) : ObservableObject
{
    public string Insert => suggestion.Insert;

    public string Label => suggestion.Label;

    public string Detail => suggestion.Detail;

    public bool IsKey => suggestion.IsKey;

    public string CountLabel => suggestion.Count is { } n ? n.ToString(CultureInfo.InvariantCulture) : "";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Accept() => accept(this);
}
