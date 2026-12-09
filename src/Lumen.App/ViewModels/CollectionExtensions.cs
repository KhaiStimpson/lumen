using System.Collections.ObjectModel;

namespace Lumen.App.ViewModels;

/// <summary>A collection helper: replaces everything in one go.</summary>
internal static class CollectionExtensions
{
    public static void ReplaceWith<T>(this ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (T item in items)
        {
            target.Add(item);
        }
    }
}
