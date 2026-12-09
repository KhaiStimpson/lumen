using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One line of the inspector's then-and-now diff.</summary>
public sealed class MiniDiffLineViewModel(DiffLine line, int indent = 0)
{
    public bool IsAdded => line.Kind == DiffLineKind.Added;

    public bool IsRemoved => line.Kind == DiffLineKind.Removed;

    public string Sign => IsAdded ? "+" : IsRemoved ? "−" : " ";

    public string NumberLabel => (IsRemoved ? line.OldNumber : line.NewNumber) is > 0 and var n ? n.ToString(CultureInfo.InvariantCulture) : "";

    public string Text => line.Text.Length >= indent ? line.Text[indent..] : line.Text.TrimStart();
}
