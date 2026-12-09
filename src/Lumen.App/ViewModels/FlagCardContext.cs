namespace Lumen.App.ViewModels;

/// <summary>A flag's card under its line in the diff.</summary>
public sealed class FlagCardContext(PullRequestViewModel owner, FlagViewModel flag)
{
    public PullRequestViewModel Owner { get; } = owner;

    public FlagViewModel Flag { get; } = flag;
}
