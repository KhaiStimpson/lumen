using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>The inbox's local branch row.</summary>
public sealed class LocalBranchItemViewModel(LocalBranchItem item, Func<LocalBranchRef, Task> open, DateTimeOffset now)
{
    public LocalBranchItem Model { get; } = item;

    public string Title => Model.Ref.WorkingTree ? "Working tree" : Model.Ref.HeadRef;

    public string Detail => $"{Model.Ref.ClonePath} · against {Model.Ref.BaseRef}";

    public string WhenLabel => Model.LastOpenedAt is null ? "" : InboxItemViewModel.Age(Model.LastOpenedAt.ToDateTimeOffset(), now);

    public ReviewProgress Progress => Model.Progress ?? new ReviewProgress();

    public string ShrinkLabel => Progress.Analysed ? ProgressText.Shrink(Progress) : "Not analysed yet";

    public string SlicesLabel => ProgressText.Slices(Progress);

    public Task OpenAsync() => open(Model.Ref);
}
