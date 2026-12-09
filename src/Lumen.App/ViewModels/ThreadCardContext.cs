namespace Lumen.App.ViewModels;

/// <summary>An existing review thread under its line.</summary>
public sealed class ThreadCardContext(PullRequestViewModel pullRequest, ThreadViewModel thread)
{
    public PullRequestViewModel PullRequest { get; } = pullRequest;

    public ThreadViewModel Thread { get; } = thread;
}
