using System.Globalization;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

public sealed partial class RelaxationViewModel(string label, int count, Action apply)
{
    public string Label => string.Create(CultureInfo.InvariantCulture, $"{label} · {count}");

    [RelayCommand]
    private void Apply() => apply();
}
