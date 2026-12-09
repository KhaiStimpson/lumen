using System.ComponentModel;
using Lumen.App.ViewModels;

namespace Lumen.App.Tests;

/// <summary>
/// Every status-line message a pull request announced, in order. The view clears the toast 3.2 s after showing it,
/// by the wall clock, so a test that reads <see cref="PullRequestViewModel.Toast"/> after pumping can find it already
/// gone on a slow machine. What was announced stays here.
/// </summary>
internal sealed class ToastLog : IDisposable
{
    private readonly PullRequestViewModel _pullRequest;
    private readonly List<string> _toasts = [];

    public ToastLog(PullRequestViewModel pullRequest)
    {
        _pullRequest = pullRequest;
        if (pullRequest.Toast is { } current)
        {
            _toasts.Add(current);
        }

        pullRequest.PropertyChanged += OnPropertyChanged;
    }

    public IReadOnlyList<string> All => _toasts;

    /// <summary>The last message announced, whether or not the view has cleared it since.</summary>
    public string? Last => _toasts.Count > 0 ? _toasts[^1] : null;

    public void Dispose() => _pullRequest.PropertyChanged -= OnPropertyChanged;

    private void OnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PullRequestViewModel.Toast) && _pullRequest.Toast is { } toast)
        {
            _toasts.Add(toast);
        }
    }
}
