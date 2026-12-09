using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

/// <summary>One line of "Still open" / "Before it posts": a fact, done or open, and where to go to deal with it.</summary>
public sealed partial class ReviewCheckViewModel(bool done, string text, Func<Task>? go = null) : ObservableObject
{
    public bool IsDone { get; } = done;

    public bool IsOpen => !IsDone;

    public string StateLabel => IsDone ? "Done" : "Open";

    public string Text { get; } = text;

    public bool HasGo => go is not null && !IsDone;

    [RelayCommand]
    public Task GoAsync() => go?.Invoke() ?? Task.CompletedTask;
}
