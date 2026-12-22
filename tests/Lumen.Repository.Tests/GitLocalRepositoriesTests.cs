using System.Security.Cryptography;
using Lumen.Domain;
using Lumen.TestSupport;

namespace Lumen.Repository.Tests;

/// <summary>Local review is read-only on the clone: the working tree, index and refs come out exactly as they went in.</summary>
public sealed class GitLocalRepositoriesTests : IDisposable
{
    private readonly FixtureRepository _repo = FixtureRepository.Create();
    private readonly string _data = Path.Combine(Path.GetTempPath(), "lumen-local-data", Guid.NewGuid().ToString("N")[..12]);

    private GitLocalRepositories Repositories => new(_data);

    public void Dispose()
    {
        _repo.Dispose();
        if (Directory.Exists(_data))
        {
            Directory.Delete(_data, recursive: true);
        }
    }

    [Fact]
    public async Task ABranchIsReadFromCommitsWithTheRightMergeBase()
    {
        LocalReview review = await Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.Branch, FixtureRepository.HeadBranch), CancellationToken.None);

        Assert.Equal(_repo.BaseSha, review.Checkout.BaseSha);
        Assert.Equal(_repo.HeadSha, review.Checkout.HeadSha);
        Assert.Equal(_repo.BaseSha, review.Checkout.MergeBaseSha);
        Assert.False(review.HasUncommittedChanges);
        Assert.Contains("diff --git a/src/Shop.Web/Program.cs b/src/Shop.Web/Program.cs", await review.Checkout.GetDiffAsync(CancellationToken.None), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilesWithSpacesAndAccentsKeepTheirPathsAndCanBeRead()
    {
        string[] paths = ["docs/My Notes.md", "docs/café.md", "docs/日本.md"];
        foreach (string path in paths)
        {
            _repo.Write(path, "one\n");
        }

        LocalReview review = await OpenCommittedAsync();

        IReadOnlyList<string> parsed = [.. UnifiedDiffParser.Parse(await review.Checkout.GetDiffAsync(CancellationToken.None)).Select(f => f.Path)];
        Assert.All(paths, path => Assert.Contains(path, parsed));
        Assert.Equal(paths.Order(StringComparer.Ordinal), (await review.Checkout.ReadHeadFilesAsync(paths, CancellationToken.None)).Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AUsersGitSettingForBlankLinesDoesNotShiftLineNumbers()
    {
        _repo.Write("notes.txt", "one\n\nthree\n");
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "notes");
        string before = _repo.Git("rev-parse", "HEAD").Trim();
        _repo.Git("config", "diff.suppressBlankEmpty", "true");
        _repo.Write("notes.txt", "one\n\nchanged\n");
        LocalReview review = await OpenCommittedAsync();

        string diff = await review.Checkout.GetRangeDiffAsync(before, review.Checkout.HeadSha, false, null, CancellationToken.None);

        Assert.Equal(3, Assert.Single(UnifiedDiffParser.Parse(diff)).Hunks[0].Lines.Single(l => l.Kind == DiffLineKind.Added).NewNumber);
    }

    [Fact]
    public async Task AnIndexLockLeftByAKilledSnapshotDoesNotBlockTheNextOne()
    {
        LocalBranchTarget target = new(_repo.Root, "main", LocalHeadKind.WorkingTree, null);
        string index = Repositories.PrivateIndexPath(target);
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        await File.WriteAllTextAsync(index + ".lock", "");
        _repo.Write("notes.txt", "new\n");

        Assert.True((await Repositories.OpenAsync(target, CancellationToken.None)).HasUncommittedChanges);
    }

    private async Task<LocalReview> OpenCommittedAsync()
    {
        _repo.Git("add", "-A");
        _repo.Git("commit", "-q", "-m", "more");
        return await Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.Branch, FixtureRepository.HeadBranch), CancellationToken.None);
    }

    [Fact]
    public async Task TheMergeBaseIsListedAndReadFromTheObjectDatabase()
    {
        LocalReview review = await Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.Branch, FixtureRepository.HeadBranch), CancellationToken.None);
        const string onlyAtHead = "src/Shop.Web/Pages/Orders/BulkEdit.cshtml";
        const string program = "src/Shop.Web/Program.cs";

        IReadOnlyList<string>? listed = await review.Checkout.ListBaseFilesAsync(CancellationToken.None);
        Assert.NotNull(listed);
        Assert.Contains(program, listed);
        Assert.DoesNotContain(onlyAtHead, listed);

        IReadOnlyDictionary<string, string> texts = await review.Checkout.ReadBaseFilesAsync([program, onlyAtHead, "src"], CancellationToken.None);
        Assert.Equal([program], texts.Keys);
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(FixtureRepository.FixtureDirectory, "base", "src", "Shop.Web", "Program.cs")), texts[program]);
    }

    [Fact]
    public async Task ABranchIsReadEvenWhenAnotherBranchIsCheckedOut()
    {
        _repo.Git("checkout", "-q", "main");
        LocalReview review = await Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.Branch, FixtureRepository.HeadBranch), CancellationToken.None);

        string? head = await review.Checkout.ReadHeadFileAsync("src/Shop.Web/Program.cs", CancellationToken.None);
        string onDisk = await File.ReadAllTextAsync(_repo.PathOf("src/Shop.Web/Program.cs"));

        Assert.NotEqual(onDisk, head);
        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(FixtureRepository.FixtureDirectory, "head", "src", "Shop.Web", "Program.cs")), head);
    }

    [Fact]
    public async Task TheWorkingTreeIncludingUncommittedAndUntrackedChangesIsSnapshotted()
    {
        _repo.Write("src/Shop.Web/Uncommitted.cs", "namespace Shop.Web;\n\npublic sealed class Uncommitted { }\n");
        _repo.Write("src/Shop.Web/Program.cs", await File.ReadAllTextAsync(_repo.PathOf("src/Shop.Web/Program.cs")) + "// edited, not committed\n");
        LocalBranchTarget target = new(_repo.Root, "main", LocalHeadKind.WorkingTree);

        LocalReview review = await Repositories.OpenAsync(target, CancellationToken.None);

        Assert.True(review.HasUncommittedChanges);
        Assert.NotEqual(_repo.HeadSha, review.Checkout.HeadSha);
        Assert.Equal(_repo.BaseSha, review.Checkout.MergeBaseSha);
        string diff = await review.Checkout.GetDiffAsync(CancellationToken.None);
        Assert.Contains("+++ b/src/Shop.Web/Uncommitted.cs", diff, StringComparison.Ordinal);
        Assert.Contains("+// edited, not committed", diff, StringComparison.Ordinal);
        Assert.EndsWith("// edited, not committed\n", await review.Checkout.ReadHeadFileAsync("src/Shop.Web/Program.cs", CancellationToken.None), StringComparison.Ordinal);

        // The private index lives outside the clone and is gone afterwards.
        Assert.StartsWith(_data, Repositories.PrivateIndexPath(target), StringComparison.Ordinal);
        Assert.False(File.Exists(Repositories.PrivateIndexPath(target)));
    }

    [Fact]
    public async Task TheSameUncommittedChangesGetTheSameSnapshotHash()
    {
        _repo.Write("notes.txt", "uncommitted\n");
        LocalBranchTarget target = new(_repo.Root, "main", LocalHeadKind.WorkingTree);

        LocalReview first = await Repositories.OpenAsync(target, CancellationToken.None);
        LocalReview second = await Repositories.OpenAsync(target, CancellationToken.None);
        _repo.Write("notes.txt", "uncommitted, then edited\n");
        LocalReview third = await Repositories.OpenAsync(target, CancellationToken.None);

        Assert.Equal(first.Checkout.HeadSha, second.Checkout.HeadSha);
        Assert.NotEqual(first.Checkout.HeadSha, third.Checkout.HeadSha);
    }

    [Fact]
    public async Task ACleanWorkingTreeIsJustTheHeadCommit()
    {
        LocalReview review = await Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.WorkingTree), CancellationToken.None);

        Assert.Equal(_repo.HeadSha, review.Checkout.HeadSha);
        Assert.False(review.HasUncommittedChanges);
        Assert.Equal($"{FixtureRepository.HeadBranch} (working tree)", review.HeadLabel);
    }

    [Fact]
    public async Task TheUsersWorkingTreeIndexAndRefsAreUntouched()
    {
        // A realistic mess: a staged change, an unstaged change on top of it, an untracked file and an ignored file.
        _repo.Write(".gitignore", "*.log\n");
        _repo.Git("add", ".gitignore");
        _repo.Write("src/Shop.Web/Program.cs", await File.ReadAllTextAsync(_repo.PathOf("src/Shop.Web/Program.cs")) + "// staged\n");
        _repo.Git("add", "src/Shop.Web/Program.cs");
        _repo.Write("src/Shop.Web/Program.cs", await File.ReadAllTextAsync(_repo.PathOf("src/Shop.Web/Program.cs")) + "// unstaged\n");
        _repo.Write("scratch/untracked.cs", "// untracked\n");
        _repo.Write("debug.log", "ignored\n");

        _repo.Git("status", "--porcelain");
        (string Status, string Index, string Refs, string Head, string Files, string Stash) before = Fingerprint();
        await Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.WorkingTree), CancellationToken.None);
        LocalReview review = await Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.Branch, FixtureRepository.HeadBranch), CancellationToken.None);
        await review.Checkout.GetDiffAsync(CancellationToken.None);
        await review.Checkout.ReadHeadFileAsync("src/Shop.Web/Program.cs", CancellationToken.None);
        (string Status, string Index, string Refs, string Head, string Files, string Stash) after = Fingerprint();

        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.Index, after.Index);
        Assert.Equal(before.Refs, after.Refs);
        Assert.Equal(before.Head, after.Head);
        Assert.Equal(before.Files, after.Files);
        Assert.Equal(before.Stash, after.Stash);
    }

    [Fact]
    public async Task UnknownRefsAndFoldersAreExplained()
    {
        ArgumentException missingBase = await Assert.ThrowsAsync<ArgumentException>(() => Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "nope", LocalHeadKind.WorkingTree), CancellationToken.None));
        ArgumentException missingFolder = await Assert.ThrowsAsync<ArgumentException>(() => Repositories.OpenAsync(new LocalBranchTarget(Path.Combine(_repo.Root, "missing"), "main", LocalHeadKind.WorkingTree), CancellationToken.None));
        ArgumentException optionLike = await Assert.ThrowsAsync<ArgumentException>(() => Repositories.OpenAsync(new LocalBranchTarget(_repo.Root, "main", LocalHeadKind.Branch, "--output=x"), CancellationToken.None));

        Assert.Contains("'nope'", missingBase.Message, StringComparison.Ordinal);
        Assert.Contains("isn't a folder", missingFolder.Message, StringComparison.Ordinal);
        Assert.Contains("--output=x", optionLike.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDefaultBaseIsMainWhenThereIsNoRemote()
    {
        Assert.Equal("main", await Repositories.DefaultBaseAsync(_repo.Root, CancellationToken.None));
    }

    private (string Status, string Index, string Refs, string Head, string Files, string Stash) Fingerprint()
    {
        string index = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(_repo.Root, ".git", "index"))))
            + File.GetLastWriteTimeUtc(Path.Combine(_repo.Root, ".git", "index")).Ticks;
        string files = string.Join('\n', Directory.EnumerateFiles(_repo.Root, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(f => $"{Path.GetRelativePath(_repo.Root, f)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))} {File.GetLastWriteTimeUtc(f).Ticks}"));
        return (
            // --no-optional-locks: git status otherwise refreshes the index itself, which would hide what the product did.
            _repo.Git("--no-optional-locks", "status", "--porcelain=v2", "--untracked-files=all", "--ignored"),
            index,
            _repo.Git("for-each-ref", "--format=%(refname) %(objectname)"),
            File.ReadAllText(Path.Combine(_repo.Root, ".git", "HEAD")),
            files,
            _repo.Git("stash", "list"));
    }
}
