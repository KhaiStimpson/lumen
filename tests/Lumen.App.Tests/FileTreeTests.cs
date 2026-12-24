using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The changed-files tree: a list of the rows that show, which looks and answers the keys as a tree.</summary>
public sealed class FileTreeTests
{
    [Fact]
    public void ClosingAFolderTakesItsRowsAndOpeningItBringsThemBackAsTheyWere()
    {
        FileTreeRows rows = Rows("a/b/one.cs", "a/b/two.cs", "a/c/three.cs", "a/four.cs", "five.cs");
        Assert.Equal(["a:0", "b:1", "one.cs:2", "two.cs:2", "c:1", "three.cs:2", "four.cs:1", "five.cs:0"], Names(rows));

        FileTreeNode a = rows[0];
        FileTreeNode b = rows[1];
        b.IsExpanded = false;
        Assert.Equal(["a:0", "b:1", "c:1", "three.cs:2", "four.cs:1", "five.cs:0"], Names(rows));

        a.IsExpanded = false;
        Assert.Equal(["a:0", "five.cs:0"], Names(rows));

        // A folder turned while it has no row shows that way once its own folder opens.
        b.IsExpanded = true;
        Assert.Equal(["a:0", "five.cs:0"], Names(rows));
        a.IsExpanded = true;
        Assert.Equal(["a:0", "b:1", "one.cs:2", "two.cs:2", "c:1", "three.cs:2", "four.cs:1", "five.cs:0"], Names(rows));
    }

    [Fact]
    public void AReplacedTreeNoLongerTurnsTheRows()
    {
        FileTreeRows rows = Rows("a/one.cs", "b.cs");
        FileTreeNode old = rows[0];

        rows.Show(FileTreeNode.Build([File("c/two.cs")]));
        old.IsExpanded = false;

        Assert.Equal(["c:0", "two.cs:1"], Names(rows));
    }

    [AvaloniaFact]
    public async Task AThousandFilesHaveControlsOnlyForTheRowsOnScreen()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFiles();
        pr.TreeRows.Show(FileTreeNode.Build(Enumerable.Range(0, 1000).Select(i => File($"src/Area{i / 20}/File{i}.cs"))));
        await Fixture.PumpAsync(10);

        FileTreeView tree = session.Find<FileTreeView>("FileTree");
        Assert.True(tree.ItemCount > 1000);
        Assert.InRange(tree.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 100);

        tree.ScrollIntoView(tree.ItemCount - 1);
        await Fixture.PumpAsync(10);
        Assert.Contains(tree.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == pr.TreeRows[^1].Name && t.IsEffectivelyVisible);
        Assert.InRange(tree.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 100);
    }

    [AvaloniaFact]
    public async Task TheArrowKeysWalkCloseAndOpenTheTree()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFiles();
        await Fixture.PumpAsync(10);
        FileTreeView tree = session.Find<FileTreeView>("FileTree");
        FileTreeNode file = pr.SelectedNode!;
        Assert.Equal(pr.SelectedFile, file.File);
        tree.ContainerFromItem(file)!.Focus();

        // Left on a file goes to its folder, and again closes it; the file on screen stays.
        await session.PressAsync(PhysicalKey.ArrowLeft);
        FileTreeNode folder = pr.SelectedNode!;
        Assert.Contains(file, folder.Children);
        await session.PressAsync(PhysicalKey.ArrowLeft);
        Assert.False(folder.IsExpanded);
        Assert.DoesNotContain(file, pr.TreeRows);
        Assert.Equal(file.File, pr.SelectedFile);

        // Right opens it, and again goes to the first thing in it; so does Down.
        await session.PressAsync(PhysicalKey.ArrowRight);
        Assert.True(folder.IsExpanded);
        Assert.Contains(file, pr.TreeRows);
        Assert.Same(folder, pr.SelectedNode);
        await session.PressAsync(PhysicalKey.ArrowRight);
        Assert.Same(folder.Children[0], pr.SelectedNode);
        await session.PressAsync(PhysicalKey.ArrowLeft);
        Assert.Same(folder, pr.SelectedNode);
        await session.PressAsync(PhysicalKey.ArrowDown);
        Assert.Same(folder.Children[0], pr.SelectedNode);
    }

    [AvaloniaFact]
    public async Task RightOnAFileGoesToTheRowBelow()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFiles();
        await Fixture.PumpAsync(10);
        FileTreeView tree = session.Find<FileTreeView>("FileTree");
        FileTreeNode file = pr.TreeRows.First(n => !n.IsFolder);
        int at = pr.TreeRows.IndexOf(file);
        tree.SelectedIndex = at;
        await Fixture.PumpAsync();
        tree.ContainerFromIndex(at)!.Focus();

        await session.PressAsync(PhysicalKey.ArrowRight);

        Assert.Equal(at + 1, tree.SelectedIndex);
    }

    [AvaloniaFact]
    public async Task AFileReadInAClosedFolderIsSelectedAgainWhenTheFolderOpens()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        pr.ShowFiles();
        await Fixture.PumpAsync(10);
        FileTreeNode file = pr.SelectedNode!;
        FileTreeNode folder = pr.TreeRows.Single(n => n.Children.Contains(file));

        folder.IsExpanded = false;
        await Fixture.PumpAsync();
        Assert.Equal(file.File, pr.SelectedFile);
        folder.IsExpanded = true;
        await Fixture.PumpAsync();

        Assert.Same(file, pr.SelectedNode);
        Assert.Same(file, session.Find<FileTreeView>("FileTree").SelectedItem);
    }

    private static FileTreeRows Rows(params string[] paths)
    {
        FileTreeRows rows = [];
        rows.Show(FileTreeNode.Build(paths.Select(File)));
        return rows;
    }

    private static FileEntryViewModel File(string path) => new(new ChangedFileSummary { Path = path, Additions = 1 });

    private static List<string> Names(FileTreeRows rows) => [.. rows.Select(r => $"{r.Name}:{r.Depth}")];
}
