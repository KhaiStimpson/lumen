using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

/// <summary>A link with its reason in words ("page loads `orders-edit.js`"), shown under "Why these files are together".</summary>
public sealed class SliceEdgeViewModel(SliceEdge edge)
{
    public SliceEdge Model { get; } = edge;

    public string From => FileName(Model.From);

    public string To => FileName(Model.To);

    public string Reason => Model.Reason;

    public bool IsPossible => Model.Possible;

    private static string FileName(string node)
    {
        string path = node.Split("::", 2)[0];
        string name = PathNames.FileName(path);
        return node.Contains("::", StringComparison.Ordinal) ? $"{name} · {node.Split("::", 2)[1]}" : name;
    }
}
