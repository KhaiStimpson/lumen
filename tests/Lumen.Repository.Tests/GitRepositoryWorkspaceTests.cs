using System.Diagnostics;
using Lumen.Domain;

namespace Lumen.Repository.Tests;

public sealed class GitRepositoryWorkspaceTests : IAsyncLifetime
{
    private TestRemote _remote = null!;

    public async ValueTask InitializeAsync() => _remote = await TestRemote.CreateAsync();

    public ValueTask DisposeAsync()
    {
        _remote.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task CheckoutReturnsShasAndMergeBaseAndWritesNoWorkingTree()
    {
        RecordingProgress progress = new();
        GitRepositoryWorkspace workspace = new(_remote.Options());

        IPullRequestCheckout checkout = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, progress, CancellationToken.None);

        Assert.Equal(_remote.BaseSha, checkout.BaseSha);
        Assert.Equal(_remote.HeadSha, checkout.HeadSha);
        Assert.Equal(_remote.ForkPointSha, checkout.MergeBaseSha);
        Assert.NotEqual(checkout.BaseSha, checkout.MergeBaseSha);

        // The pull request is read from the clone: none of its files are written anywhere.
        Assert.Equal("", checkout.RootPath);
        await checkout.ReadHeadFilesAsync(await checkout.ListHeadFilesAsync(CancellationToken.None), CancellationToken.None);
        Assert.Equal(["repos"], Directory.GetDirectories(_remote.CacheRoot).Select(Path.GetFileName));
        Assert.Empty(Directory.EnumerateFiles(_remote.CacheRoot, "Added.cs", SearchOption.AllDirectories));
        string config = await File.ReadAllTextAsync(Path.Combine(_remote.CacheRoot, "repos", "octo", "widgets.git", "config"));
        Assert.Contains("partialclonefilter = blob:none", config, StringComparison.Ordinal);

        Assert.Equal(["Cloning octo/widgets…", "Fetching pull request…"], progress.Messages);
    }

    [Fact]
    public async Task DiffIsBetweenMergeBaseAndHead()
    {
        IPullRequestCheckout checkout = await CheckoutAsync();

        string diff = await checkout.GetDiffAsync(CancellationToken.None);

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
        IPullRequestCheckout checkout = await CheckoutAsync();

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
        IPullRequestCheckout checkout = await CheckoutAsync();

        IReadOnlyList<string>? listed = await checkout.ListBaseFilesAsync(CancellationToken.None);
        Assert.NotNull(listed);
        Assert.Contains("src/Widget.cs", listed);
        Assert.Contains("src/Old.cs", listed);
        Assert.DoesNotContain("src/Added.cs", listed);

        // A directory, a missing file and a path outside the repository are left out; the rest stay in step.
        IReadOnlyDictionary<string, string> texts = await checkout.ReadBaseFilesAsync(["src/Widget.cs", "src", "nope/missing.txt", "../x", "data/big.txt", "README.md"], CancellationToken.None);
        Assert.Equal(["README.md", "data/big.txt", "src/Widget.cs"], texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(await checkout.ReadBaseFileAsync("src/Widget.cs", CancellationToken.None), texts["src/Widget.cs"]);
        Assert.Equal(TestRemote.BigFileBase, texts["data/big.txt"]);
    }

    [Fact]
    public async Task ReadHeadFileReadsTheHeadCommitAndRejectsTraversal()
    {
        IPullRequestCheckout checkout = await CheckoutAsync();

        Assert.Equal("class Widget\n{\n    int Size => 2;\n}\n", await checkout.ReadHeadFileAsync("src/Widget.cs", CancellationToken.None));
        Assert.Equal("class Added { }\n", await checkout.ReadHeadFileAsync("src\\Added.cs", CancellationToken.None));
        Assert.Equal(TestRemote.BigFileHead, await checkout.ReadHeadFileAsync("data/big.txt", CancellationToken.None));
        Assert.Null(await checkout.ReadHeadFileAsync("src/Old.cs", CancellationToken.None));
        Assert.Null(await checkout.ReadHeadFileAsync("src", CancellationToken.None));

        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync("../../repos/octo/widgets.git/config", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync("src/../../x", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync(Path.Combine(_remote.RepoPath, "README.md"), CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync("/etc/passwd", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadHeadFileAsync(".git", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => checkout.ReadBaseFileAsync("../x", CancellationToken.None));
    }

    [Fact]
    public async Task SecondCheckoutReusesTheClone()
    {
        IPullRequestCheckout first = await CheckoutAsync();

        RecordingProgress progress = new();
        GitRepositoryWorkspace workspace = new(_remote.Options());
        IPullRequestCheckout second = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, progress, CancellationToken.None);

        Assert.Empty(progress.Messages);
        Assert.Equal(first.MergeBaseSha, second.MergeBaseSha);
        Assert.Equal(await first.GetDiffAsync(CancellationToken.None), await second.GetDiffAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ANewHeadIsFetchedIntoTheClone()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());
        IPullRequestCheckout first = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, null, CancellationToken.None);
        string newHead = await _remote.AddFeatureCommitAsync("src/Later.cs", "class Later { }\n");

        RecordingProgress progress = new();
        IPullRequestCheckout second = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, newHead, progress, CancellationToken.None);

        Assert.Equal(["Fetching pull request…"], progress.Messages);
        Assert.Equal("class Later { }\n", await second.ReadHeadFileAsync("src/Later.cs", CancellationToken.None));
        Assert.Null(await first.ReadHeadFileAsync("src/Later.cs", CancellationToken.None));
        Assert.Contains("+++ b/src/Later.cs", await second.GetDiffAsync(CancellationToken.None), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WorktreesWrittenByEarlierVersionsAreRemovedAndTheClonesKept()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());
        IPullRequestCheckout checkout = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, null, CancellationToken.None);
        string gitDir = Path.Combine(_remote.CacheRoot, "repos", "octo", "widgets.git");

        // What an earlier version left behind: a real worktree of the clone, with a read-only file in it.
        string left = Path.Combine(_remote.CacheRoot, "worktrees", "octo-widgets", _remote.HeadSha[..12]);
        Directory.CreateDirectory(Path.GetDirectoryName(left)!);
        await TestRemote.RunInAsync(gitDir, "worktree", "add", "--detach", "--", left, _remote.HeadSha);
        File.SetAttributes(Path.Combine(left, "src", "Added.cs"), FileAttributes.ReadOnly);

        WorktreeCleanupResult result = await workspace.RemoveLeftoverWorktreesAsync(CancellationToken.None);

        Assert.Equal(1, result.Removed);
        Assert.Equal(0, result.Failed);
        Assert.True(result.BytesFreed > 0);
        Assert.False(Directory.Exists(Path.Combine(_remote.CacheRoot, "worktrees")));
        GitResult listed = await TestRemote.RunInAsync(gitDir, "worktree", "list");
        Assert.DoesNotContain(_remote.HeadSha[..12], listed.StandardOutput, StringComparison.OrdinalIgnoreCase);

        // The clone is untouched: the pull request still reads, without asking the remote again.
        RecordingProgress progress = new();
        IPullRequestCheckout again = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, progress, CancellationToken.None);
        Assert.Empty(progress.Messages);
        Assert.Equal("class Added { }\n", await again.ReadHeadFileAsync("src/Added.cs", CancellationToken.None));
        Assert.Equal(await checkout.GetDiffAsync(CancellationToken.None), await again.GetDiffAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CleanupWithNothingLeftOverDoesNothing()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());

        Assert.Equal(new WorktreeCleanupResult(0, 0, 0), await workspace.RemoveLeftoverWorktreesAsync(CancellationToken.None));

        await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, null, CancellationToken.None);
        Assert.Equal(new WorktreeCleanupResult(0, 0, 0), await workspace.RemoveLeftoverWorktreesAsync(CancellationToken.None));
        Assert.True(Directory.Exists(Path.Combine(_remote.CacheRoot, "repos", "octo", "widgets.git")));
    }

    [Fact]
    public async Task DeletingAFolderNeverReachesThroughALinkInIt()
    {
        string outside = Path.Combine(_remote.Root, "outside");
        Directory.CreateDirectory(outside);
        string kept = Path.Combine(outside, "kept.txt");
        await File.WriteAllTextAsync(kept, "not ours");
        File.SetAttributes(kept, FileAttributes.ReadOnly);

        string folder = Path.Combine(_remote.Root, "doomed");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        await File.WriteAllTextAsync(Path.Combine(folder, "sub", "ours.txt"), "ours");
        await LinkDirectoryAsync(Path.Combine(folder, "sub", "link"), outside);

        GitRepositoryWorkspace.DeleteDirectory(folder);

        Assert.False(Directory.Exists(folder));
        Assert.Equal("not ours", await File.ReadAllTextAsync(kept));
        Assert.True(File.GetAttributes(kept).HasFlag(FileAttributes.ReadOnly));
        File.SetAttributes(kept, FileAttributes.Normal);
    }

    /// <summary>A link to a folder: a junction on Windows (a symbolic link needs a privilege there), a symbolic link elsewhere.</summary>
    private static async Task LinkDirectoryAsync(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        ProcessStartInfo info = new("cmd.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "/c", "mklink", "/J", link, target })
        {
            info.ArgumentList.Add(arg);
        }

        using Process process = System.Diagnostics.Process.Start(info)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        Assert.True(new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint));
    }

    [Fact]
    public async Task APrefetchedPullRequestOpensWithoutFetchingAndHasItsDiffContents()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());
        await workspace.PrefetchAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, CancellationToken.None);

        // The diff's files are in the clone without asking the _remote.
        string gitDir = Path.Combine(_remote.CacheRoot, "repos", "octo", "widgets.git");
        string blob = await RunGitAsync(gitDir, "rev-parse", $"{_remote.HeadSha}:src/Widget.cs");
        await RunGitAsync(gitDir, "cat-file", "-e", blob.Trim(), noLazyFetch: true);

        RecordingProgress progress = new();
        IPullRequestCheckout checkout = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, progress, CancellationToken.None);
        Assert.Empty(progress.Messages);
        Assert.Contains("+++ b/src/Added.cs", await checkout.GetDiffAsync(CancellationToken.None), StringComparison.Ordinal);
    }

    private static async Task<string> RunGitAsync(string gitDir, string command, string argument, bool noLazyFetch = false) =>
        await RunGitAsync(gitDir, [command, argument], noLazyFetch);

    private static async Task<string> RunGitAsync(string gitDir, string command, string first, string second, bool noLazyFetch = false) =>
        await RunGitAsync(gitDir, [command, first, second], noLazyFetch);

    private static async Task<string> RunGitAsync(string gitDir, string[] args, bool noLazyFetch)
    {
        ProcessStartInfo info = new("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(gitDir);
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        if (noLazyFetch)
        {
            info.Environment["GIT_NO_LAZY_FETCH"] = "1";
        }

        using Process process = System.Diagnostics.Process.Start(info)!;
        string output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return output;
    }

    [Fact]
    public async Task TheWholeHeadIsListedAndReadFetchingWhatTheCloneLacks()
    {
        IPullRequestCheckout checkout = await CheckoutAsync();

        IReadOnlyList<string> listed = await checkout.ListHeadFilesAsync(CancellationToken.None);
        Assert.Equal(["README.md", "data/big.txt", "src/Added.cs", "src/Widget.cs"], listed.Order(StringComparer.Ordinal));

        // The clone is blobless and nothing has asked for a file yet: it holds none of their contents.
        string gitDir = Path.Combine(_remote.CacheRoot, "repos", "octo", "widgets.git");
        string readme = (await RunGitAsync(gitDir, "rev-parse", $"{_remote.HeadSha}:README.md")).Trim();
        await Assert.ThrowsAnyAsync<Exception>(() => RunGitAsync(gitDir, "cat-file", "-e", readme, noLazyFetch: true));

        // A path the head doesn't have is left out, and doesn't stop the rest.
        IReadOnlyDictionary<string, string> texts = await checkout.ReadHeadFilesAsync([.. listed, "src/Old.cs", "nope/missing.txt"], CancellationToken.None);
        Assert.Equal(listed.Order(StringComparer.Ordinal), texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("# Widgets\n", texts["README.md"]);
        Assert.Equal("class Added { }\n", texts["src/Added.cs"]);
        Assert.Equal(TestRemote.BigFileHead, texts["data/big.txt"]);

        // They were fetched into the clone, so the next reader asks nobody.
        await RunGitAsync(gitDir, "cat-file", "-e", readme, noLazyFetch: true);
        Assert.Equal(texts, await checkout.ReadHeadFilesAsync(listed, CancellationToken.None));
    }

    [Fact]
    public async Task HeadFilesFetchedAheadAreAllHeldBeforeAnyIsRead()
    {
        IPullRequestCheckout checkout = await CheckoutAsync();
        IReadOnlyList<string> listed = await checkout.ListHeadFilesAsync(CancellationToken.None);

        await checkout.FetchHeadFilesAsync([.. listed, "nope/missing.txt"], CancellationToken.None);

        string gitDir = Path.Combine(_remote.CacheRoot, "repos", "octo", "widgets.git");
        foreach (string path in listed)
        {
            string blob = (await RunGitAsync(gitDir, "rev-parse", $"{_remote.HeadSha}:{path}")).Trim();
            await RunGitAsync(gitDir, "cat-file", "-e", blob, noLazyFetch: true);
        }
    }

    [Fact]
    public async Task AFileNameWithALineBreakIsNotReadAndDoesNotShiftTheOthers()
    {
        // Git allows a line break in a file name. One request to git is one line, so such a name would be read as two
        // requests and every later file would get the answer meant for the one before it.
        const string odd = "src/Odd\nREADME.md";
        string head = await _remote.AddFeatureEntryAsync(odd, copyOf: "src/Added.cs");
        IPullRequestCheckout checkout = await new GitRepositoryWorkspace(_remote.Options()).CheckoutAsync(TestRemote.Key, _remote.BaseSha, head, null, CancellationToken.None);

        IReadOnlyList<string> listed = await checkout.ListHeadFilesAsync(CancellationToken.None);
        Assert.Contains(odd, listed);

        IReadOnlyDictionary<string, string> texts = await checkout.ReadHeadFilesAsync([odd, "src/Widget.cs", "README.md", "src/Added.cs"], CancellationToken.None);
        Assert.Equal(["README.md", "src/Added.cs", "src/Widget.cs"], texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("class Widget\n{\n    int Size => 2;\n}\n", texts["src/Widget.cs"]);
        Assert.Equal("# Widgets\n", texts["README.md"]);
        Assert.Equal("class Added { }\n", texts["src/Added.cs"]);
        Assert.Null(await checkout.ReadHeadFileAsync(odd, CancellationToken.None));
    }

    [Fact]
    public async Task FilesAreReadAsBytesForWhatIsNotText()
    {
        byte[] assembly = [0x4D, 0x5A, 0x90, 0x00, 0xFF, 0xFE, 0x00, 0x0A, 0x0D, 0x80];
        string head = await _remote.AddFeatureCommitAsync("lib/Vendor.dll", assembly);
        IPullRequestCheckout checkout = await new GitRepositoryWorkspace(_remote.Options()).CheckoutAsync(TestRemote.Key, _remote.BaseSha, head, null, CancellationToken.None);

        IReadOnlyDictionary<string, byte[]> atHead = await checkout.ReadBinaryFilesAsync(["lib/Vendor.dll", "lib/Missing.dll", "../x.dll"], fromBase: false, CancellationToken.None);
        Assert.Equal(["lib/Vendor.dll"], atHead.Keys);
        Assert.Equal(assembly, atHead["lib/Vendor.dll"]);
        Assert.Empty(await checkout.ReadBinaryFilesAsync(["lib/Vendor.dll"], fromBase: true, CancellationToken.None));
    }

    [Fact]
    public async Task AFileReadsFromGitAsItWouldFromDiskWhateverItsEncoding()
    {
        byte[] utf16 = System.Text.Encoding.Unicode.GetPreamble().Concat(System.Text.Encoding.Unicode.GetBytes("class Wide { } // ünïcode\n")).ToArray();
        byte[] utf8Bom = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes("class Marked { }\n")).ToArray();
        await _remote.AddFeatureCommitAsync("src/Wide.cs", utf16);
        string head = await _remote.AddFeatureCommitAsync("src/Marked.cs", utf8Bom);
        IPullRequestCheckout checkout = await new GitRepositoryWorkspace(_remote.Options()).CheckoutAsync(TestRemote.Key, _remote.BaseSha, head, null, CancellationToken.None);

        IReadOnlyDictionary<string, string> fromGit = await checkout.ReadHeadFilesAsync(["src/Wide.cs", "src/Marked.cs", "src/Widget.cs"], CancellationToken.None);

        // The same bytes in a file on disk, read the way a file is read.
        string onDisk = Path.Combine(_remote.Root, "on-disk.cs");
        await File.WriteAllBytesAsync(onDisk, utf16);
        Assert.Equal(await File.ReadAllTextAsync(onDisk), fromGit["src/Wide.cs"]);
        await File.WriteAllBytesAsync(onDisk, utf8Bom);
        Assert.Equal(await File.ReadAllTextAsync(onDisk), fromGit["src/Marked.cs"]);

        Assert.Equal("class Wide { } // ünïcode\n", fromGit["src/Wide.cs"]);
        Assert.Equal("class Marked { }\n", fromGit["src/Marked.cs"]);
        Assert.Equal(fromGit["src/Wide.cs"], await checkout.ReadHeadFileAsync("src/Wide.cs", CancellationToken.None));
    }

    [Fact]
    public async Task ConcurrentCheckoutsOfSameRepositoryDoNotRace()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());

        IPullRequestCheckout[] checkouts = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, null, CancellationToken.None)));

        // All of them fetch the files the clone lacks at once.
        IReadOnlyList<string> listed = await checkouts[0].ListHeadFilesAsync(CancellationToken.None);
        IReadOnlyDictionary<string, string>[] read = await Task.WhenAll(checkouts.Select(c => c.ReadHeadFilesAsync(listed, CancellationToken.None)));
        Assert.All(read, texts => Assert.Equal(read[0], texts));
        Assert.Equal(4, read[0].Count);
        Assert.Equal("class Added { }\n", await checkouts[3].ReadHeadFileAsync("src/Added.cs", CancellationToken.None));
    }

    [Fact]
    public async Task TokenProviderDoesNotAffectNonGitHubRemotes()
    {
        int calls = 0;
        GitRepositoryWorkspace workspace = new(_remote.Options(_ =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult<string?>("secret-token");
        }));

        IPullRequestCheckout checkout = await workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, null, CancellationToken.None);

        Assert.True(calls > 0);
        string config = await File.ReadAllTextAsync(Path.Combine(_remote.CacheRoot, "repos", "octo", "widgets.git", "config"));
        Assert.DoesNotContain("secret-token", config, StringComparison.Ordinal);
        Assert.DoesNotContain("extraheader", config, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await checkout.ReadBaseFileAsync("src/Widget.cs", CancellationToken.None));
    }

    [Fact]
    public async Task UnknownCommitFailsWithClearError()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());
        string missing = new('a', 40);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, missing, null, CancellationToken.None));

        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--upload-pack=evil")]
    [InlineData("HEAD")]
    [InlineData("abc123")]
    public async Task InvalidShaIsRejected(string sha)
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());

        await Assert.ThrowsAsync<ArgumentException>(() =>
            workspace.CheckoutAsync(TestRemote.Key, _remote.BaseSha, sha, null, CancellationToken.None));
    }

    [Fact]
    public async Task InvalidRepositoryNameIsRejected()
    {
        GitRepositoryWorkspace workspace = new(_remote.Options());
        PullRequestKey key = new(new RepositoryRef("..", "widgets"), 7);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            workspace.CheckoutAsync(key, _remote.BaseSha, _remote.HeadSha, null, CancellationToken.None));
    }

    private Task<IPullRequestCheckout> CheckoutAsync() =>
        new GitRepositoryWorkspace(_remote.Options()).CheckoutAsync(TestRemote.Key, _remote.BaseSha, _remote.HeadSha, null, CancellationToken.None);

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
