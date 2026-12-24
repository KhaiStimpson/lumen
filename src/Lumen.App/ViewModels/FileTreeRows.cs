using System.ComponentModel;
using Avalonia.Collections;

namespace Lumen.App.ViewModels;

/// <summary>
/// The changed-files tree as the rows that show, top to bottom: a folder's files follow it while it is open. A flat
/// list lets the view make controls for the rows on screen alone, where a tree makes them for every file.
/// </summary>
public sealed class FileTreeRows : AvaloniaList<FileTreeNode>
{
    /// <summary>A folder opened, so files that had no row have one again.</summary>
    public event EventHandler? RowsShown;

    /// <summary>Shows <paramref name="roots"/> in place of whatever was there.</summary>
    public void Show(IReadOnlyList<FileTreeNode> roots)
    {
        Clear();
        foreach (FileTreeNode folder in roots.SelectMany(n => n.Descendants().Prepend(n)).Where(n => n.IsFolder))
        {
            folder.PropertyChanged += OnFolderChanged;
        }

        AddRange(roots.SelectMany(Rows));
    }

    private void OnFolderChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A folder without a row is in a closed one, or belongs to a tree this one has replaced.
        if (e.PropertyName != nameof(FileTreeNode.IsExpanded) || sender is not FileTreeNode folder || IndexOf(folder) is var at && at < 0)
        {
            return;
        }

        if (folder.IsExpanded)
        {
            InsertRange(at + 1, folder.Children.SelectMany(Rows).ToList());
            RowsShown?.Invoke(this, EventArgs.Empty);
            return;
        }

        int end = at + 1;
        while (end < Count && this[end].Depth > folder.Depth)
        {
            end++;
        }

        if (end > at + 1)
        {
            RemoveRange(at + 1, end - at - 1);
        }
    }

    private static IEnumerable<FileTreeNode> Rows(FileTreeNode node) =>
        node.IsExpanded ? node.Children.SelectMany(Rows).Prepend(node) : [node];
}
