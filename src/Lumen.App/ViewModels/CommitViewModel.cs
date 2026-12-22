using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

public sealed partial class CommitViewModel(CommitInfo commit, int index, DateTimeOffset now) : ObservableObject
{
    public CommitInfo Model { get; } = commit;

    public int Index { get; } = index;

    public string ShortSha => CommitSha.Abbreviate(Model.Sha);

    public string Headline => Model.Headline;

    public string Author => Model.Author;

    public string AgeLabel => InboxItemViewModel.Age(Model.AuthoredAt?.ToDateTimeOffset() ?? now, now);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
