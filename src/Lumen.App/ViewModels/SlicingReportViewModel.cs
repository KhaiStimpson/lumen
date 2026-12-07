using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// The anonymized slicing report card (docs/overhaul.md, "Anonymized slicing report"): the engine builds and
/// leak-checks the report, the card shows all of it, and only Save writes it, to a file the user picks. A report that
/// failed the leak check shows where, and can't be saved.
/// </summary>
public sealed partial class SlicingReportViewModel : ObservableObject
{
    private readonly IReviewSource _source;
    private readonly PullRequestRef _pullRequest;
    private readonly Func<IReportFileSaver?> _saver;
    private readonly Action _close;
    private string _suggestedFileName = "slicing-report.json";

    public SlicingReportViewModel(IReviewSource source, PullRequestRef pullRequest, Func<IReportFileSaver?> saver, Action close)
    {
        _source = source;
        _pullRequest = pullRequest;
        _saver = saver;
        _close = close;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial string Text { get; private set; } = "";

    public bool HasText => Text.Length > 0;

    [ObservableProperty]
    public partial bool IsLoading { get; private set; }

    /// <summary>What went wrong: the leak check's field and word, or why there is no report. Null when all is well.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    public partial string? Problem { get; private set; }

    public bool HasProblem => Problem is not null;

    /// <summary>"Saved to slicing-report-….json", after a save.</summary>
    [ObservableProperty]
    public partial string? Status { get; private set; }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        IsLoading = true;
        try
        {
            var reply = await _source.GetSlicingReportAsync(_pullRequest, cancellationToken).ConfigureAwait(true);
            if (reply.SuggestedFileName.Length > 0)
            {
                _suggestedFileName = reply.SuggestedFileName;
            }

            if (reply.Passed)
            {
                Text = reply.Text;
                Problem = null;
            }
            else
            {
                Text = "";
                Problem = $"Not exported: {reply.LeakField} {reply.LeakProblem} (\"{reply.LeakToken}\"). Nothing was written. This message stays on this machine.";
            }
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.FailedPrecondition)
        {
            Problem = ex.Status.Detail;
        }
        catch (Exception ex) when (ex is RpcException or NotSupportedException)
        {
            Problem = "The report isn't available: " + (ex is RpcException rpc ? rpc.Status.Detail : ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool CanSave() => HasText;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        if (_saver() is not { } saver)
        {
            Status = "Saving isn't available here.";
            return;
        }

        try
        {
            var saved = await saver.SaveAsync(_suggestedFileName, Text, CancellationToken.None).ConfigureAwait(true);
            Status = saved is null ? null : $"Saved to {saved}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "Couldn't save: " + ex.Message;
        }
    }

    [RelayCommand]
    private void Close() => _close();
}
