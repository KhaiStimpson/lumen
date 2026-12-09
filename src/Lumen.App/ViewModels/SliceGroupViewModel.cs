namespace Lumen.App.ViewModels;

/// <summary>A heading in the slice list: "Pages", "Across slices", "Nothing to read".</summary>
public sealed class SliceGroupViewModel(string title, IReadOnlyList<SliceViewModel> slices)
{
    public string Title { get; } = title;

    public IReadOnlyList<SliceViewModel> Slices { get; } = slices;
}
