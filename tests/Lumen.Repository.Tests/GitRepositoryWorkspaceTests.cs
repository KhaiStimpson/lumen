using Lumen.Domain;

namespace Lumen.Repository.Tests;

public sealed class GitRepositoryWorkspaceTests : IAsyncLifetime
{
    private TestRemote remote = null!;

    public async Task InitializeAsync() => remote = await TestRemote.CreateAsync();

    public Task DisposeAsync()
    {
        remote.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task CheckoutReturnsShasMergeBaseAndHeadWorktree()
    {
        var progress = new RecordingProgress();
        var workspace = new GitRepositoryWorkspace(remote.Options());

        var checkout = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, progress, CancellationToken.None);
        await checkout.WhenWorkingTreeReadyAsync(CancellationToken.None);

        Assert.Equal(remote.BaseSha, checkout.BaseSha);
        Assert.Equal(remote.HeadSha, checkout.HeadSha);
        Assert.Equal(remote.ForkPointSha, checkout.MergeBaseSha);
        Assert.NotEqual(checkout.BaseSha, checkout.MergeBaseSha);

        var expectedRoot = Path.Combine(remote.CacheRoot, "worktrees", "octo-widgets", remote.HeadSha[..12]);
        Assert.Equal(Path.GetFullPath(expectedRoot), checkout.RootPath);
        Assert.True(File.Exists(Path.Combine(checkout.RootPath, "src", "Added.cs")));
        Assert.False(File.Exists(Path.Combine(checkout.RootPath, "src", "Old.cs")));
        Assert.Equal("# Widgets\n", await File.ReadAllTextAsync(Path.Combine(checkout.RootPath, "README.md")));
        var config = await File.ReadAllTextAsync(Path.Combine(remote.CacheRoot, "repos", "octo", "widgets.git", "config"));
        Assert.Contains("partialclonefilter = blob:none", config, StringComparison.Ordinal);

        Assert.Equal(["Cloning octo/widgets…", "Fetching pull request…", "Checking out head…"], progress.Messages);
    }

    [Fact]
    public async Task DiffIsBetweenMergeBaseAndHead()
    {
        var checkout = await CheckoutAsync();

        var diff = await checkout.GetDiffAsync(CancellationToken.None);

        Assert.Contains("diff --git a/src/Widget.cs b/src/Widget.cs", diff, StringComparison.Ordinal);
        Assert.Contains("@@ -1,4 +1,4 @@", diff, StringComparison.Ordinal);
        Assert.Contains("-    int Size => 1;\n+    int Size => 2;", diff, StringComparison.Ordinal);
        Assert.Contains("new file mode 100644", diff, StringComparison.Ordinal);
        Assert.Contains("+++ b/src/Added.cs", diff, StringComparison.Ordinal);
        Assert.Contains("deleted file mode 100644", diff, StringComparison.Ordinal);
        Assert.Contains("--- a/src/Old.cs", diff, StringComparison.Ordinal);
        Assert.Contains("+line 20000 changed", diff, StringComparison.Ordinal);
        Assert.DoesNotContain("README.md", diff, StringComparison.Ordinal);
        Assert.Equal(TestRemote.BigFileLines / 1000, diff.Split('\n').Count(l => l.StartsWith("+line ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ReadBaseFileReadsMergeBaseContent()
    {
        var checkout = await CheckoutAsync();

        Assert.Equal("class Widget\n{\n    int Size => 1;\n}\n", await checkout.ReadBaseFileAsync("src/Widget.cs", CancellationToken.None));
        Assert.Equal("class Old { }\n", await checkout.ReadBaseFileAsync("src/Old.cs", CancellationToken.None));
        Assert.Equal("# Widgets\n", await checkout.ReadBaseFileAsync("README.md", CancellationToken.None));
        Assert.Equal(TestRemote.BigFileBase, await checkout.ReadBaseFileAsync("data/big.txt", CancellationToken.None));
        Assert.Null(await checkout.ReadBaseFileAsync("src/Added.cs", CancellationToken.None));
        Assert.Null(await checkout.ReadBaseFileAsync("src", CancellationToken.None));
        Assert.Null(await checkout.ReadBaseFileAsync("nope/missing.txt", CancellationToken.None));
    }

    [Fact]
    public async Task TheMergeBaseIsListedAndReadInOneBatch()
    {
        var checkout = await CheckoutAsync();

        var listed = await checkout.ListBaseFilesAsync(CancellationToken.None);
        Assert.NotNull(listed);
        Assert.Contains("src/Widget.cs", listed);
        Assert.Contains("src/Old.cs", listed);
        Assert.DoesNotContain("src/Added.cs", listed);

        // A directory, a missing file and a path outside the repository are left out; the rest stay in step.
        var texts = await checkout.ReadBaseFilesAsync(["src/Widget.cs", "src", "nope/missing.txt", "../x", "data/big.txt", "README.md"], CancellationToken.None);
        Assert.Equal(["README.md", "data/big.txt", "src/Widget.cs"], texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(await checkout.ReadBaseFileAsync("src/Widget.cs", CancellationToken.None), texts["src/Widget.cs"]);
        Assert.Equal(TestRemote.BigFileBase, texts["data/big.txt"]);
    }

    [Fact]
    public async Task ReadHeadFileReadsWorktreeAndRejectsTraversal()
    {
        var checkout = await CheckoutAsync();

        Assert.Equal("class Widget\n{\n    int Size => 2;\n}\n", await checkout.ReadHeadFileAsync("src/Widget.cs", CancellationToken.None));
        Assert.Equal("class Added { }\n", await checkout.ReadHeadFileAsync("src\\Added.cs", CancellationToken.None));
        Assert.Equal(TestRemote.BigFileHead, await checkout.ReadHeadFileAsync("data/big.txt", CancellationToken.None));
        Assert.Null(await checkout.ReadHeadFileAsync("src/Old.cs", CancellationToken.None));
        Assert.Null(await checkout.ReadHeadFileAsync("src", CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync("../../repos/octo/widgets.git/config", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync("src/../../x", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync(Path.Combine(remote.RepoPath, "README.md"), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync("/etc/passwd", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync(".git", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadBaseFileAsync("../x", CancellationToken.None));
    }

    [Fact]
    public async Task SecondCheckoutReusesCloneAndWorktree()
    {
        var first = await CheckoutAsync();
        var marker = Path.Combine(first.RootPath, "marker.tmp");
        await File.WriteAllTextAsync(marker, "still here");

        var progress = new RecordingProgress();
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var second = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, progress, CancellationToken.None);
        await second.WhenWorkingTreeReadyAsync(CancellationToken.None);

        Assert.Empty(progress.Messages);
        Assert.Equal(first.RootPath, second.RootPath);
        Assert.Equal(first.MergeBaseSha, second.MergeBaseSha);
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public async Task NewHeadIsFetchedIntoNewWorktree()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var first = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None);
        var newHead = await remote.AddFeatureCommitAsync("src/Later.cs", "class Later { }\n");

        var progress = new RecordingProgress();
        var second = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, newHead, progress, CancellationToken.None);
        await second.WhenWorkingTreeReadyAsync(CancellationToken.None);

        Assert.Equal(["Fetching pull request…", "Checking out head…"], progress.Messages);
        Assert.NotEqual(first.RootPath, second.RootPath);
        Assert.Equal("class Later { }\n", await second.ReadHeadFileAsync("src/Later.cs", CancellationToken.None));
        Assert.Null(await first.ReadHeadFileAsync("src/Later.cs", CancellationToken.None));
        Assert.Contains("+++ b/src/Later.cs", await second.GetDiffAsync(CancellationToken.None), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BrokenWorktreeDirectoryIsRecreated()
    {
        var first = await CheckoutAsync();
        GitRepositoryWorkspace.DeleteDirectory(first.RootPath);
        Directory.CreateDirectory(first.RootPath);
        await File.WriteAllTextAsync(Path.Combine(first.RootPath, "junk.txt"), "junk");

        var second = await CheckoutAsync();

        Assert.False(File.Exists(Path.Combine(second.RootPath, "junk.txt")));
        Assert.True(File.Exists(Path.Combine(second.RootPath, "src", "Added.cs")));
    }

    [Fact]
    public async Task TheDiffAndHeadFilesDoNotWaitForTheWorkingTree()
    {
        // A file where the worktree should go makes "git worktree add" fail: only the working tree is lost.
        var worktree = Path.Combine(remote.CacheRoot, "worktrees", "octo-widgets", remote.HeadSha[..12]);
        Directory.CreateDirectory(Path.GetDirectoryName(worktree)!);
        await File.WriteAllTextAsync(worktree, "in the way");

        var checkout = await new GitRepositoryWorkspace(remote.Options())
            .CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None);

        Assert.Contains("+++ b/src/Added.cs", await checkout.GetDiffAsync(CancellationToken.None), StringComparison.Ordinal);
        Assert.Equal("class Widget\n{\n    int Size => 2;\n}\n", await checkout.ReadHeadFileAsync("src/Widget.cs", CancellationToken.None));
        Assert.Equal(TestRemote.BigFileHead, await checkout.ReadHeadFileAsync("data/big.txt", CancellationToken.None));
        Assert.Null(await checkout.ReadHeadFileAsync("src/Old.cs", CancellationToken.None));
        Assert.Null(await checkout.ReadHeadFileAsync("src", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync("../x", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync(".git", CancellationToken.None));
        await Assert.ThrowsAnyAsync<Exception>(() => checkout.WhenWorkingTreeReadyAsync(CancellationToken.None));
    }

    [Fact]
    public async Task APrefetchedPullRequestOpensWithoutFetchingAndHasItsDiffContents()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        await workspace.PrefetchAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, CancellationToken.None);

        // Nothing written to disk for it, and the diff's files are in the clone without asking the remote.
        Assert.False(Directory.Exists(Path.Combine(remote.CacheRoot, "worktrees", "octo-widgets", remote.HeadSha[..12])));
        var gitDir = Path.Combine(remote.CacheRoot, "repos", "octo", "widgets.git");
        var blob = await RunGitAsync(gitDir, "rev-parse", $"{remote.HeadSha}:src/Widget.cs");
        await RunGitAsync(gitDir, "cat-file", "-e", blob.Trim(), noLazyFetch: true);

        var progress = new RecordingProgress();
        var checkout = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, progress, CancellationToken.None);
        await checkout.WhenWorkingTreeReadyAsync(CancellationToken.None);
        Assert.Equal(["Checking out head…"], progress.Messages);
        Assert.Contains("+++ b/src/Added.cs", await checkout.GetDiffAsync(CancellationToken.None), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherPullRequestOfTheRepositoryIsNotHeldUpByAWorkingTreeBeingWritten()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var first = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None);
        var newHead = await remote.AddFeatureCommitAsync("src/Later.cs", "class Later { }\n");

        var second = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, newHead, null, CancellationToken.None);
        await Task.WhenAll(first.WhenWorkingTreeReadyAsync(CancellationToken.None), second.WhenWorkingTreeReadyAsync(CancellationToken.None));

        Assert.Equal("class Later { }\n", await second.ReadHeadFileAsync("src/Later.cs", CancellationToken.None));
        Assert.True(File.Exists(Path.Combine(first.RootPath, "src", "Added.cs")));
        Assert.False(File.Exists(Path.Combine(first.RootPath, "src", "Later.cs")));
    }

    private static async Task<string> RunGitAsync(string gitDir, string command, string argument, bool noLazyFetch = false) =>
        await RunGitAsync(gitDir, [command, argument], noLazyFetch);

    private static async Task<string> RunGitAsync(string gitDir, string command, string first, string second, bool noLazyFetch = false) =>
        await RunGitAsync(gitDir, [command, first, second], noLazyFetch);

    private static async Task<string> RunGitAsync(string gitDir, string[] args, bool noLazyFetch)
    {
        var info = new System.Diagnostics.ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(gitDir);
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        if (noLazyFetch)
        {
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
        }

        using var process = System.Diagnostics.Process.Start(info)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return output;
    }

    [Fact]
    public async Task TheWholeHeadIsListedAndReadWithoutAWorkingTree()
    {
        // A file where the worktree should go makes "git worktree add" fail.
        var worktree = Path.Combine(remote.CacheRoot, "worktrees", "octo-widgets", remote.HeadSha[..12]);
        Directory.CreateDirectory(Path.GetDirectoryName(worktree)!);
        await File.WriteAllTextAsync(worktree, "in the way");
        var checkout = await new GitRepositoryWorkspace(remote.Options())
            .CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None);

        var listed = await checkout.ListHeadFilesAsync(CancellationToken.None);
        Assert.Equal(["README.md", "data/big.txt", "src/Added.cs", "src/Widget.cs"], listed.Order(StringComparer.Ordinal));

        // The unchanged README's contents were never fetched: with no working tree to bring them, git fetches them.
        var texts = await checkout.ReadHeadFilesAsync(listed, CancellationToken.None);
        Assert.Equal("# Widgets\n", texts["README.md"]);
        Assert.Equal("class Added { }\n", texts["src/Added.cs"]);
        Assert.Equal(TestRemote.BigFileHead, texts["data/big.txt"]);
    }

    [Fact]
    public async Task AFileReadsTheSameFromGitAsFromTheWorkingTreeWhateverItsEncoding()
    {
        var utf16 = System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes("class Wide { } // ünïcode\n")).ToArray();
        var utf8Bom = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes("class Marked { }\n")).ToArray();
        await remote.AddFeatureCommitAsync("src/Wide.cs", utf16);
        var head = await remote.AddFeatureCommitAsync("src/Marked.cs", utf8Bom);
        var checkout = await new GitRepositoryWorkspace(remote.Options()).CheckoutAsync(TestRemote.Key, remote.BaseSha, head, null, CancellationToken.None);
        await checkout.WhenWorkingTreeReadyAsync(CancellationToken.None);

        string[] paths = ["src/Wide.cs", "src/Marked.cs", "src/Widget.cs"];
        var fromGit = await checkout.ReadHeadFilesAsync(paths, CancellationToken.None);
        foreach (var path in paths)
        {
            Assert.Equal(await File.ReadAllTextAsync(Path.Combine(checkout.RootPath, path)), fromGit[path]);
        }

        Assert.Equal("class Wide { } // ünïcode\n", fromGit["src/Wide.cs"]);
    }

    [Fact]
    public async Task ConcurrentCheckoutsOfSameRepositoryDoNotRace()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());

        var checkouts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None)));

        await Task.WhenAll(checkouts.Select(c => c.WhenWorkingTreeReadyAsync(CancellationToken.None)));
        Assert.All(checkouts, c => Assert.Equal(checkouts[0].RootPath, c.RootPath));
        Assert.Equal("class Added { }\n", await checkouts[3].ReadHeadFileAsync("src/Added.cs", CancellationToken.None));
    }

    [Fact]
    public async Task TokenProviderDoesNotAffectNonGitHubRemotes()
    {
        var calls = 0;
        var workspace = new GitRepositoryWorkspace(remote.Options(_ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<string?>("secret-token");
        }));

        var checkout = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None);
        await checkout.WhenWorkingTreeReadyAsync(CancellationToken.None);

        Assert.True(calls > 0);
        var config = await File.ReadAllTextAsync(Path.Combine(remote.CacheRoot, "repos", "octo", "widgets.git", "config"));
        Assert.DoesNotContain("secret-token", config, StringComparison.Ordinal);
        Assert.DoesNotContain("extraheader", config, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await checkout.ReadBaseFileAsync("src/Widget.cs", CancellationToken.None));
    }

    [Fact]
    public async Task UnknownCommitFailsWithClearError()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var missing = new string('a', 40);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, missing, null, CancellationToken.None));

        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--upload-pack=evil")]
    [InlineData("HEAD")]
    [InlineData("abc123")]
    public async Task InvalidShaIsRejected(string sha)
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, sha, null, CancellationToken.None));
    }

    [Fact]
    public async Task InvalidRepositoryNameIsRejected()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var key = new PullRequestKey(new RepositoryRef("..", "widgets"), 7);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            workspace.CheckoutAsync(key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None));
    }

    [Fact]
    public async Task CleanupKeepsRecentlyUsedWorktrees()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var checkout = await ReadyAsync(workspace, remote.HeadSha);

        var result = await workspace.RemoveUnusedWorktreesAsync(TimeSpan.FromDays(14), DateTimeOffset.UtcNow.AddDays(13), CancellationToken.None);

        Assert.Equal(new WorktreeCleanupResult(0, 0, 0), result);
        Assert.True(File.Exists(Path.Combine(checkout.RootPath, "src", "Added.cs")));
    }

    [Fact]
    public async Task CleanupRemovesUnusedWorktreesAndTheyCanBeCheckedOutAgain()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var oldHead = remote.HeadSha;
        var old = await ReadyAsync(workspace, oldHead);
        var newHead = await remote.AddFeatureCommitAsync("src/Later.cs", "class Later { }\n");
        var current = await ReadyAsync(workspace, newHead);
        Directory.SetLastWriteTimeUtc(old.RootPath, DateTime.UtcNow.AddDays(-20));

        var result = await workspace.RemoveUnusedWorktreesAsync(TimeSpan.FromDays(14), DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(1, result.Removed);
        Assert.True(result.BytesFreed > 0);
        Assert.False(Directory.Exists(old.RootPath));
        Assert.True(Directory.Exists(current.RootPath));
        var listed = await TestRemote.RunInAsync(Path.Combine(remote.CacheRoot, "repos", "octo", "widgets.git"), "worktree", "list");
        Assert.DoesNotContain(oldHead[..12], listed.StandardOutput, StringComparison.OrdinalIgnoreCase);

        var again = await ReadyAsync(workspace, oldHead);
        Assert.Equal("class Added { }\n", await again.ReadHeadFileAsync("src/Added.cs", CancellationToken.None));
    }

    [Fact]
    public async Task ReopeningAPullRequestMarksItsWorktreeUsed()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());
        var first = await ReadyAsync(workspace, remote.HeadSha);
        Directory.SetLastWriteTimeUtc(first.RootPath, DateTime.UtcNow.AddDays(-20));

        await ReadyAsync(workspace, remote.HeadSha);
        var result = await workspace.RemoveUnusedWorktreesAsync(TimeSpan.FromDays(14), DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(0, result.Removed);
        Assert.True(Directory.Exists(first.RootPath));
    }

    [Fact]
    public async Task CleanupWithNothingCachedDoesNothing()
    {
        var workspace = new GitRepositoryWorkspace(remote.Options());

        var result = await workspace.RemoveUnusedWorktreesAsync(TimeSpan.Zero, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(new WorktreeCleanupResult(0, 0, 0), result);
    }

    private async Task<IPullRequestCheckout> ReadyAsync(GitRepositoryWorkspace workspace, string headSha)
    {
        var checkout = await workspace.CheckoutAsync(TestRemote.Key, remote.BaseSha, headSha, null, CancellationToken.None);
        await checkout.WhenWorkingTreeReadyAsync(CancellationToken.None);
        return checkout;
    }

    private async Task<IPullRequestCheckout> CheckoutAsync()
    {
        var checkout = await new GitRepositoryWorkspace(remote.Options())
            .CheckoutAsync(TestRemote.Key, remote.BaseSha, remote.HeadSha, null, CancellationToken.None);
        await checkout.WhenWorkingTreeReadyAsync(CancellationToken.None);
        return checkout;
    }

    private sealed class RecordingProgress : IProgress<string>
    {
        public List<string> Messages { get; } = [];

        public void Report(string value)
        {
            lock (Messages)
            {
                Messages.Add(value);
            }
        }
    }
}
