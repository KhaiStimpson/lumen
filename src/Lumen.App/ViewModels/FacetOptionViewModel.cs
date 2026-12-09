using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

public sealed partial class FacetOptionViewModel(FacetViewModel facet, string value, string detail, int count, bool isChecked) : ObservableObject
{
    public string Value => value;

    public string Detail => detail;

    public string CountLabel => count.ToString(CultureInfo.InvariantCulture);

    public bool IsChecked => isChecked;

    [RelayCommand]
    private void Toggle() => facet.Toggle(value);
}
