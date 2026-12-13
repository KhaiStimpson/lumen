using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class LabelViewModel(Label label)
{
    public string Name => label.Name;

    /// <summary>The GitHub label colour, or null (the swatch then shows fg-3).</summary>
    public string? Color => label.Color.Length == 6 ? $"#{label.Color}" : null;
}
