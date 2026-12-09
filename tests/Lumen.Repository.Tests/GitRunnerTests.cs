using System.Diagnostics;

namespace Lumen.Repository.Tests;

public sealed class GitRunnerTests
{
    private readonly GitRunner git = new();

    [Fact]
    public async Task NonZeroExitThrowsWithCommandAndStandardError()
    {
        GitCommandException error = await Assert.ThrowsAsync<GitCommandException>(() =>
            git.RunAsync(Path.GetTempPath(), ["rev-parse", "--verify", "definitely-not-a-ref"], CancellationToken.None));

        Assert.Equal(128, error.ExitCode);
        Assert.Contains("rev-parse --verify definitely-not-a-ref", error.Command, StringComparison.Ordinal);
        Assert.Contains("core.quotepath=false", error.Command, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(error.StandardError));
    }

    [Fact]
    public async Task ThrowOnErrorFalseReturnsResult()
    {
        GitResult result = await git.RunAsync(Path.GetTempPath(), ["rev-parse", "--verify", "nope"], CancellationToken.None, throwOnError: false);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.StandardError);
    }

    [Fact]
    public async Task EnvironmentConfigIsVisibleToGit()
    {
        Dictionary<string, string> env = new Dictionary<string, string>
        {
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = "lumen.probe",
            ["GIT_CONFIG_VALUE_0"] = "hello",
        };

        GitResult result = await git.RunAsync(Path.GetTempPath(), ["config", "--get", "lumen.probe"], CancellationToken.None, env);

        Assert.Equal("hello", result.StandardOutput.Trim());
    }

    [Fact]
    public async Task StandardInputReachesGit()
    {
        GitResult result = await git.RunAsync(Path.GetTempPath(), ["hash-object", "--stdin"], CancellationToken.None, standardInput: "hello\n");

        Assert.Equal("ce013625030ba8dba906f756967f9e9ca394464a", result.StandardOutput.Trim());
    }

    [Fact]
    public async Task GitLfsIsToldNotToDownloadAnything()
    {
        // An alias that starts with "!" runs in git's shell, with the environment git itself was given.
        GitResult result = await git.RunAsync(Path.GetTempPath(), ["-c", "alias.lfs-setting=!echo $GIT_LFS_SKIP_SMUDGE", "lfs-setting"], CancellationToken.None);

        Assert.Equal("1", result.StandardOutput.Trim());
    }

    [Fact]
    public async Task LargeOutputDoesNotDeadlock()
    {
        using TestRemote remote = await TestRemote.CreateAsync();

        GitResult result = await git.RunAsync(
            remote.RepoPath,
            ["log", "-p", "--all", "--stat", "-U100000"],
            CancellationToken.None,
            timeout: TimeSpan.FromMinutes(1));

        Assert.True(result.StandardOutput.Length > 200_000);
    }

    [Fact]
    public async Task CancellationKillsProcess()
    {
        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        Stopwatch stopwatch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            git.RunAsync(Path.GetTempPath(), ["-c", "alias.wait=!sleep 30", "wait"], cts.Token));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task TimeoutThrowsTimeoutException()
    {
        await Assert.ThrowsAsync<TimeoutException>(() =>
            git.RunAsync(Path.GetTempPath(), ["-c", "alias.wait=!sleep 30", "wait"], CancellationToken.None, timeout: TimeSpan.FromMilliseconds(300)));
    }
}
