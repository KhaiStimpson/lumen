using Lumen.Engine.Hosting;
using Lumen.Repository;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lumen.Engine.Tests;

public sealed class WorktreeCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lumen-cleanup-tests", Guid.NewGuid().ToString("N")[..12]);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task StartingTheEngineDoesNotWaitForTheCleanup()
    {
        string old = LeftoverWorktree();
        using WorktreeCleanup cleanup = Cleanup(TimeSpan.FromHours(1));

        Task start = cleanup.StartAsync(CancellationToken.None);

        Assert.True(start.IsCompletedSuccessfully);
        Assert.False(cleanup.ExecuteTask!.IsCompleted);
        await cleanup.StopAsync(CancellationToken.None);
        Assert.True(cleanup.ExecuteTask.IsCompleted);
        Assert.False(cleanup.ExecuteTask.IsFaulted);
        Assert.True(Directory.Exists(old));
    }

    [Fact]
    public async Task LeftoverWorktreesAreRemovedInTheBackground()
    {
        string old = LeftoverWorktree();
        using WorktreeCleanup cleanup = Cleanup(TimeSpan.Zero);

        await cleanup.StartAsync(CancellationToken.None);
        await cleanup.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(Directory.Exists(old));
    }

    /// <summary>A worktree as an earlier version wrote it: pull requests are read from the clone now.</summary>
    private string LeftoverWorktree()
    {
        string worktree = Path.Combine(_root, "worktrees", "octo-widgets", "0123456789ab");
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, "README.md"), "# Widgets\n");
        return worktree;
    }

    private WorktreeCleanup Cleanup(TimeSpan delay) => new(
        new GitRepositoryWorkspace(new RepositoryWorkspaceOptions { CacheRoot = _root }),
        new EngineOptions { DataDirectory = _root, WorktreeCleanupDelay = delay },
        TimeProvider.System,
        NullLogger<WorktreeCleanup>.Instance);
}
