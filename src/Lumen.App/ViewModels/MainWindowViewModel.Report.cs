using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.App.Services;

namespace Lumen.App.ViewModels;

/// <summary>The anonymized slicing report card over the review screen (docs/overhaul.md, "Anonymized slicing report").</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The open report card; null when closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSlicingReportOpen))]
    public partial SlicingReportViewModel? SlicingReport { get; private set; }

    public bool IsSlicingReportOpen => SlicingReport is not null;

    /// <summary>Saves the report where the user picks; set by the window.</summary>
    public IReportFileSaver? ReportSaver { get; set; }

    /// <summary>Opens the card and asks the engine for the report of the open review (a pull request or a local branch).</summary>
    public async Task ExportSlicingReportAsync()
    {
        if (PullRequest is not { } pr)
        {
            return;
        }

        var report = new SlicingReportViewModel(_source, pr.Ref, () => ReportSaver, CloseSlicingReport);
        SlicingReport = report;
        await report.LoadAsync(CancellationToken.None).ConfigureAwait(true);
    }

    public void CloseSlicingReport() => SlicingReport = null;
}
