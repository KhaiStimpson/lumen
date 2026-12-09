namespace Lumen.Domain;

public sealed record PullRequestTarget(PullRequestKey PullRequest) : ReviewTarget
{
    public override string Key => "pr:" + PullRequest;

    public override string DisplayName => PullRequest.ToString();

    public override bool CanPost => true;
}
