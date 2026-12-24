using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.ViewModels;

/// <summary>A folder or file in the changed-files tree. Single-child folder chains are compacted ("src/Web/Services").</summary>
public sealed partial class FileTreeNode : ObservableObject
{
    public FileTreeNode(string name, string path, FileEntryViewModel? file)
    {
        Name = name;
        Path = path;
        File = file;
    }

    public string Name { get; private set; }

    public string Path { get; }

    public FileEntryViewModel? File { get; }

    public bool IsFolder => File is null;

    /// <summary>How many folders it is in, for its row's indent.</summary>
    public int Depth { get; private set; }

    public ObservableCollection<FileTreeNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    public static IReadOnlyList<FileTreeNode> Build(IEnumerable<FileEntryViewModel> files)
    {
        FileTreeNode root = new("", "", null);
        foreach (FileEntryViewModel file in files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            FileTreeNode node = root;
            string[] parts = file.Path.Split('/');
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string folderPath = string.Join('/', parts[..(i + 1)]);
                FileTreeNode? next = node.Children.FirstOrDefault(c => c.IsFolder && c.Path == folderPath);
                if (next is null)
                {
                    next = new FileTreeNode(parts[i], folderPath, null);
                    node.Children.Add(next);
                }

                node = next;
            }

            node.Children.Add(new FileTreeNode(parts[^1], file.Path, file));
        }

        foreach (FileTreeNode child in root.Children)
        {
            Compact(child);
        }

        Arrange(root, 0);
        return [.. root.Children];
    }

    public IEnumerable<FileTreeNode> Descendants() =>
        Children.SelectMany(c => c.Descendants().Prepend(c));

    private static void Compact(FileTreeNode node)
    {
        while (node.IsFolder && node.Children.Count == 1 && node.Children[0].IsFolder)
        {
            FileTreeNode only = node.Children[0];
            node.Name = $"{node.Name}/{only.Name}";
            node.Children.Clear();
            foreach (FileTreeNode grandChild in only.Children)
            {
                node.Children.Add(grandChild);
            }
        }

        foreach (FileTreeNode child in node.Children)
        {
            Compact(child);
        }
    }

    /// <summary>Folders before files at each level, like an editor's explorer.</summary>
    private static void Arrange(FileTreeNode node, int depth)
    {
        List<FileTreeNode> sorted = node.Children.OrderBy(c => c.IsFolder ? 0 : 1).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        node.Children.Clear();
        foreach (FileTreeNode child in sorted)
        {
            child.Depth = depth;
            node.Children.Add(child);
            Arrange(child, depth + 1);
        }
    }
}
