using Lumen.Domain;

namespace Lumen.Repository.Tests;

/// <summary>"Since last review" and commit ranges against a real local repository.</summary>
public sealed class RangeDiffTests : IAsyncLifetime
{
    private TestRemote remote = null!;

    public async Task InitializeAsync() => remote = await TestRemote.CreateAsync();

    public Task DisposeAsync()
    {
        remote.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task RangeDiffShowsOnlyTheNewCommitsChanges()
    {
        string reviewed = remote.HeadSha;
        string head = await remote.AddFeatureCommitAsync("src/Widget.cs", "class Widget\n{\n    int Size => 3;\n}\n");
        IPullRequestCheckout checkout = await new GitRepositoryWorkspace(remote.Options()).CheckoutAsync(TestRemote.Key, remote.BaseSha, head, null, CancellationToken.None);

        string diff = await checkout.GetRangeDiffAsync(reviewed, head, false, null, CancellationToken.None);

        Assert.Contains("-    int Size => 2;\n+    int Size => 3;", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("Added.cs", diff, StringComparison.Ordinal);
        Assert.True(await checkout.IsAncestorAsync(reviewed, head, CancellationToken.None));

        string onlyWidget = await checkout.GetRangeDiffAsync(checkout.MergeBaseSha, head, false, ["src/Widget.cs"], CancellationToken.None);
        Assert.DoesNotContain("Added.cs", onlyWidget, StringComparison.Ordinal);
        Assert.Contains("+    int Size => 3;", onlyWidget, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhitespaceOnlyChangesDisappearWithIgnoreWhitespace()
    {
        string reviewed = remote.HeadSha;
        string head = await remote.AddFeatureCommitAsync("src/Widget.cs", "class Widget\n{\n        int Size => 2;\n}\n");
        IPullRequestCheckout checkout = await new GitRepositoryWorkspace(remote.Options()).CheckoutAsync(TestRemote.Key, remote.BaseSha, head, null, CancellationToken.None);

        Assert.Contains("Size", await checkout.GetRangeDiffAsync(reviewed, head, false, null, CancellationToken.None), StringComparison.Ordinal);
        Assert.Equal("", (await checkout.GetRangeDiffAsync(reviewed, head, true, null, CancellationToken.None)).Trim());
    }

    [Fact]
    public async Task AForcePushedAwayHeadIsNotAnAncestorButCanStillBeCompared()
    {
        string reviewed = remote.HeadSha;

        // Rewrite history: a new commit on the fork point replaces the reviewed head.
        await remote.RunAsync("checkout", "-q", "--detach", remote.ForkPointSha);
        await File.WriteAllTextAsync(Path.Combine(remote.RepoPath, "src", "Widget.cs"), "class Widget\n{\n    int Size => 5;\n}\n");
        await remote.RunAsync("commit", "-q", "-am", "rewritten");
        string rewritten = (await remote.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        await remote.RunAsync("update-ref", $"refs/pull/{TestRemote.PullNumber}/head", rewritten);
        await remote.RunAsync("checkout", "-q", "main");

        GitRepositoryWorkspace workspace = new GitRepositoryWorkspace(remote.Options());
        IPullRequestCheckout checkout = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, rewritten, null, CancellationToken.None);

        Assert.True(await checkout.EnsureCommitAsync(reviewed, CancellationToken.None));
        Assert.False(await checkout.IsAncestorAsync(reviewed, rewritten, CancellationToken.None));
        string diff = await checkout.GetRangeDiffAsync(reviewed, rewritten, false, ["src/Widget.cs"], CancellationToken.None);
        Assert.Contains("-    int Size => 2;\n+    int Size => 5;", diff, StringComparison.Ordinal);

        Assert.False(await checkout.EnsureCommitAsync(new string('e', 40), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.GetRangeDiffAsync("HEAD~1", rewritten, false, null, CancellationToken.None));
    }

    [Fact]
    public async Task ARenamedFileStaysARenameOnlyWhenBothPathsAreGiven()
    {
        // A new commit moves Widget.cs into a folder untouched.
        string reviewed = remote.HeadSha;
        await remote.RunAsync("checkout", "-q", "--detach", $"refs/pull/{TestRemote.PullNumber}/head");
        Directory.CreateDirectory(Path.Combine(remote.RepoPath, "src", "Parts"));
        await remote.RunAsync("mv", "src/Widget.cs", "src/Parts/Widget.cs");
        await remote.RunAsync("commit", "-q", "-m", "move the widget");
        string head = (await remote.RunAsync("rev-parse", "HEAD")).StandardOutput.Trim();
        await remote.RunAsync("update-ref", $"refs/pull/{TestRemote.PullNumber}/head", head);
        await remote.RunAsync("checkout", "-q", "main");
        IPullRequestCheckout checkout = await new GitRepositoryWorkspace(remote.Options()).CheckoutAsync(TestRemote.Key, remote.BaseSha, head, null, CancellationToken.None);

        // Limited to the new path git can't see where the file came from, so the whole file looks added.
        string newPathOnly = await checkout.GetRangeDiffAsync(reviewed, head, true, ["src/Parts/Widget.cs"], CancellationToken.None);
        Assert.Contains("new file mode", newPathOnly, StringComparison.Ordinal);

        string bothPaths = await checkout.GetRangeDiffAsync(reviewed, head, true, ["src/Widget.cs", "src/Parts/Widget.cs"], CancellationToken.None);
        Assert.Contains("similarity index 100%", bothPaths, StringComparison.Ordinal);
        Assert.Contains("rename from src/Widget.cs", bothPaths, StringComparison.Ordinal);
        Assert.Contains("rename to src/Parts/Widget.cs", bothPaths, StringComparison.Ordinal);
        Assert.DoesNotContain("new file mode", bothPaths, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CommitsAfterAReviewedHeadListOldestFirstAndFilesReadAtAnyOfThem()
    {
        string reviewed = remote.HeadSha;
        string second = await remote.AddFeatureCommitAsync("src/Widget.cs", "class Widget\n{\n    int Size => 3;\n}\n");
        string head = await remote.AddFeatureCommitAsync("src/Widget.cs", "class Widget\n{\n    int Size => 4;\n}\n");
        IPullRequestCheckout checkout = await new GitRepositoryWorkspace(remote.Options()).CheckoutAsync(TestRemote.Key, remote.BaseSha, head, null, CancellationToken.None);

        IReadOnlyList<CommitHeadline> commits = await checkout.ListCommitsAsync(reviewed, head, CancellationToken.None);

        Assert.Equal([second, head], commits.Select(c => c.Sha));
        Assert.All(commits, c => Assert.Equal("more feature", c.Headline));
        Assert.Equal("class Widget\n{\n    int Size => 2;\n}\n", await checkout.ReadFileAtAsync(reviewed, "src/Widget.cs", CancellationToken.None));
        Assert.Null(await checkout.ReadFileAtAsync(reviewed, "src/Missing.cs", CancellationToken.None));
    }
}
