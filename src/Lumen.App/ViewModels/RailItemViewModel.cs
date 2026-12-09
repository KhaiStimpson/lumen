using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.ViewModels;

public sealed partial class RailItemViewModel(string name, string query, int count, bool hasUnread, bool isSaved, string tip) : ObservableObject
{
    public string Name => name;

    public string Query => query;

    public int Count => count;

    public string CountLabel => count.ToString(CultureInfo.InvariantCulture);

    public bool HasUnread => hasUnread;

    public bool IsSaved => isSaved;

    public string? Tip => tip.Length == 0 ? null : tip;

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}
