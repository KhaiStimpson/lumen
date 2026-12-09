using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed partial class InspectorSliceViewModel(ProgressSlice slice, int number, int widest, Func<InspectorSliceViewModel, Task> open)
{
    public string Id => slice.Id;

    public int Number => number;

    /// <summary>"1 · Contacts / Enrich page".</summary>
    public string Label => string.Create(CultureInfo.InvariantCulture, $"{number} · {slice.Title}");

    public string LinesLabel => slice.OpenLines > 0 ? slice.OpenLines.ToString("N0", CultureInfo.InvariantCulture) : "folded";

    public bool IsReviewed => slice.Reviewed;

    /// <summary>Bar share of the widest slice, as star widths.</summary>
    public double Fill => widest == 0 ? 0 : Math.Max(slice.OpenLines, widest / 50.0);

    public double Rest => Math.Max(0, widest - Fill);

    public string Tip => string.Create(CultureInfo.InvariantCulture, $"{slice.Files} file{(slice.Files == 1 ? "" : "s")}{(slice.Reviewed ? " · reviewed" : "")}. Opens the review at this slice{(number <= 9 ? $" ({number})" : "")}.");

    [RelayCommand]
    private Task Open() => open(this);
}
