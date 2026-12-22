namespace Lumen.App.Tests;

public sealed class LaunchOptionsTests
{
    [Fact]
    public void EveryDocumentedOptionIsRead()
    {
        LaunchOptions options = LaunchOptions.Parse(
            ["--pr", "acme/shop#42", "--local-repo", @"C:\src\shop@feature/x..main", "--fixture", "fixtures/a", "--reduced-motion", "--capture", "out", "--capture-script", "dark,open"]);

        Assert.Equal(
            new LaunchOptions
            {
                PullRequest = "acme/shop#42",
                LocalRepository = @"C:\src\shop@feature/x..main",
                FixtureDirectory = "fixtures/a",
                ReducedMotion = true,
                CapturePath = "out",
                CaptureScript = "dark,open",
            },
            options);
    }

    [Fact]
    public void ABareGitHubLinkOpensThatPullRequestAndUnknownArgumentsAreIgnored()
    {
        const string link = "https://github.com/acme/shop/pull/42";

        Assert.Equal(new LaunchOptions { PullRequest = link }, LaunchOptions.Parse(["--nonsense", link]));
        Assert.Equal(new LaunchOptions(), LaunchOptions.Parse(["--pr"]));
    }
}
