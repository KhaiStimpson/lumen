using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One type or member in the file outline.</summary>
public sealed partial class OutlineEntryViewModel(OutlineItem item) : ObservableObject
{
    public OutlineItem Item { get; } = item;

    public string Name => Item.Name;

    /// <summary>"LoadRowsAsync(InvoiceExportRequest, CancellationToken)", or the name when there is nothing more to say.</summary>
    public string Detail => Item.Detail.Length > 0 ? Item.Detail : Item.Name;

    public string KindLabel => OutlineKinds.Label(Item.Kind);

    public int Depth => Item.Depth;

    /// <summary>Nested members sit to the right of their type.</summary>
    public Avalonia.Thickness Indent => new(Math.Min(Item.Depth, 6) * 14, 0, 0, 0);

    public bool IsChanged => Item.Changed;

    public string LineLabel => Item.Line.ToString(CultureInfo.InvariantCulture);

    /// <summary>The member the reader is in (follows the scroll and the caret).</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
