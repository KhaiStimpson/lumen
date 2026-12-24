using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Lumen.App.ViewModels;

namespace Lumen.App.Views;

/// <summary>
/// The changed-files tree. It looks, reads and answers the keys as a tree view does (Left and Right close and open a
/// folder, with Ctrl everything in it), and is a list of <see cref="FileTreeRows"/> underneath, so a change of a
/// thousand files costs the controls of the rows on screen.
/// </summary>
public sealed class FileTreeView : ListBox
{
    public FileTreeView()
    {
        AutomationProperties.SetControlTypeOverride(this, AutomationControlType.Tree);
        AddHandler(DoubleTappedEvent, OnDoubleTapped);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        base.PrepareContainerForItemOverride(container, item, index);
        AutomationProperties.SetControlTypeOverride(container, AutomationControlType.TreeItem);
        AutomationProperties.SetName(container, (item as FileTreeNode)?.Name);
    }

    /// <summary>Shown again: files may have been stepped through, and flags and folds arrived, while the slices were up.</summary>
    public void ComeBack()
    {
        (ItemsPanelRoot as FileTreePanel)?.FindWidestAgain();
        if (SelectedIndex >= 0)
        {
            ScrollIntoView(SelectedIndex);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && RowOf(e.Source) is { } row && Turn(row, e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    /// <summary>The tree's own keys on a row; false when the key does nothing there.</summary>
    private bool Turn(FileTreeNode row, Key key, bool everything) => key switch
    {
        Key.Left => Expand(row, false, everything) || SelectParent(row),
        Key.Subtract => Expand(row, false, everything: false) || SelectParent(row),
        Key.Right => Expand(row, true, everything) || SelectNext(row),
        Key.Add => Expand(row, true, everything: false),
        Key.Enter => Expand(row, !row.IsExpanded, everything),
        Key.Divide => Expand(row, false, everything: true),
        Key.Multiply => Expand(row, true, everything: true),
        _ => false,
    };

    private static bool Expand(FileTreeNode row, bool open, bool everything)
    {
        List<FileTreeNode> folders = [.. (everything ? row.Descendants().Prepend(row) : [row]).Where(n => n.IsFolder && n.IsExpanded != open)];
        folders.ForEach(f => f.IsExpanded = open);
        return folders.Count > 0;
    }

    private bool SelectParent(FileTreeNode row)
    {
        if (ItemsSource is not FileTreeRows rows)
        {
            return false;
        }

        int parent = rows.IndexOf(row) - 1;
        while (parent >= 0 && rows[parent].Depth >= row.Depth)
        {
            parent--;
        }

        if (parent < 0)
        {
            return false;
        }

        Select(parent);
        return true;
    }

    /// <summary>An open folder's first child; after a file, the row below it.</summary>
    private bool SelectNext(FileTreeNode row)
    {
        if (ItemsSource is not FileTreeRows rows || rows.IndexOf(row) is not (>= 0 and int at) || at + 1 >= rows.Count)
        {
            return false;
        }

        Select(at + 1);
        return true;
    }

    private void Select(int index)
    {
        ScrollIntoView(index);
        SelectedIndex = index;
        ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        // The chevron turns the folder itself, once for each tap.
        if (RowOf(e.Source) is { IsFolder: true } folder && (e.Source as Visual)?.FindAncestorOfType<ToggleButton>(includeSelf: true) is null)
        {
            folder.IsExpanded = !folder.IsExpanded;
            e.Handled = true;
        }
    }

    private static FileTreeNode? RowOf(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as FileTreeNode;
}
