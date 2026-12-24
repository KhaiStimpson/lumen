using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>
/// The file tree's rows, made as they scroll into view. Every row is as wide as the widest in the tree, with its counts
/// at the right end, so the widest is found from the few rows that could be it: the counts then stand in one column
/// wherever the reader scrolls.
/// </summary>
public sealed class FileTreePanel : VirtualizingStackPanel
{
    private const int RowsToMeasure = 8;

    private double? _widest;

    /// <summary>Rows that aren't on screen may have grown (flags, folds and threads arrive after the files).</summary>
    public void FindWidestAgain()
    {
        _widest = null;
        InvalidateMeasure();
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        _widest = null;
        base.OnItemsChanged(items, e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        Size size = base.MeasureOverride(availableSize);
        if (!double.IsInfinity(availableSize.Width))
        {
            return size;
        }

        _widest = Math.Max(_widest ?? WidestLikelyRow(availableSize), size.Width);
        return size.WithWidth(_widest.Value);
    }

    private double WidestLikelyRow(Size availableSize)
    {
        double widest = 0;
        foreach ((int index, object? item) in Items.Index().OrderByDescending(i => RoughWidth(i.Item as FileTreeNode)).Take(RowsToMeasure))
        {
            if (ItemContainerGenerator is not { } generator || !generator.NeedsContainer(item, index, out object? key))
            {
                continue;
            }

            Control row = generator.CreateContainer(item, index, key);
            generator.PrepareItemContainer(row, item, index);
            AddInternalChild(row);
            row.Measure(availableSize);
            widest = Math.Max(widest, row.DesiredSize.Width);
            generator.ClearItemContainer(row);
            RemoveInternalChild(row);
        }

        return widest;
    }

    /// <summary>Good enough to pick candidates: the indent, and about 7px for each character of the longer line and the counts.</summary>
    private static double RoughWidth(FileTreeNode? node) => node is null ? 0
        : (16 * node.Depth) + (7 * Math.Max(node.Name.Length, node.File?.RenamedFromLabel.Length ?? 0))
        + (node.File is { } file ? 7 * (file.AdditionsLabel.Length + file.DeletionsLabel.Length + file.MechanicalLabel.Length) : 0);
}
