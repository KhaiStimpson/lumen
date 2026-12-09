using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One file in a slice, in reading order, with why it is there.</summary>
public sealed partial class SliceFileViewModel(SliceFile file, FileEntryViewModel? entry, int position) : ObservableObject
{
    public SliceFile Model { get; } = file;

    /// <summary>The changed file this entry stands for; null when the snapshot didn't include it.</summary>
    public FileEntryViewModel? File { get; } = entry;

    public string Path => Model.Path;

    public string Name => Model.Path[(Model.Path.LastIndexOf('/') + 1)..];

    public string Directory => Model.Path.Contains('/', StringComparison.Ordinal) ? Model.Path[..Model.Path.LastIndexOf('/')] : "";

    /// <summary>1-based place in the reading order.</summary>
    public int Position { get; } = position;

    public string PositionLabel => Position.ToString(CultureInfo.InvariantCulture);

    /// <summary>"injected into EditModel", "page loads orders-edit.js"…</summary>
    public string Why => Model.Why;

    public string Section => Model.Section;

    /// <summary>"`EditModel` injects `IOrderService` · section OnPostSave": why it is here, and its handler section if any.</summary>
    public string WhyLine => Section.Length > 0 ? $"{Why} · section {Section}" : Why;

    public bool HasSection => Model.Section.Length > 0;

    /// <summary>Test code, read last in its slice under a "Tests" heading.</summary>
    public bool IsTest { get; } = Lumen.Domain.TestPaths.IsTest(file.Path);

    /// <summary>Lines left to read in the file, for its row in the slice list, or "folded" when none are.</summary>
    public string LinesLabel => OpenLines > 0 ? string.Create(CultureInfo.InvariantCulture, $"{OpenLines:N0}") : "folded";

    public string OutsideCallersLabel => Model.OutsideCallers switch
    {
        0 => "nothing uses it",
        1 => "used by 1 unchanged file",
        var n => string.Create(CultureInfo.InvariantCulture, $"used by {n} unchanged files"),
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LinesLabel))]
    public partial int OpenLines { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFlags), nameof(FlagLabel))]
    public partial int FlagCount { get; set; }

    public bool HasFlags => FlagCount > 0;

    public string FlagLabel => FlagCount == 1 ? "1 flag" : string.Create(CultureInfo.InvariantCulture, $"{FlagCount} flags");

    /// <summary>The file open in the diff; its row in the slice list also says why it is in the slice.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    [ObservableProperty]
    public partial bool IsMarked { get; set; }
}
