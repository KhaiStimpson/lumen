using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class LabelViewModel(Label label)
{
    public string Name => label.Name;

    public string Color => label.Color.Length == 6 ? $"#{label.Color}" : "#888888";
}
