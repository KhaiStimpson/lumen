using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class InboxSectionViewModel(InboxSection section, DateTimeOffset now)
{
    public string Id => section.Id;

    public string Title => section.Title;

    public string Detail => section.Detail;

    public IReadOnlyList<InboxItemViewModel> Items { get; } = [.. section.Items.Select(i => new InboxItemViewModel(i, now))];

    public string CountLabel => Items.Count == 0 ? "" : Items.Count.ToString(CultureInfo.InvariantCulture);

    public bool IsEmpty => Items.Count == 0;
}
