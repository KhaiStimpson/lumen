using System.Diagnostics;
using Lumen.Domain;
using Lumen.Engine.Sessions;
using Lumen.Repository;

namespace Lumen.Engine.Tests;

/// <summary>Whether a review thread's lines changed after its commit, worked out against a small real git repository.</summary>
public sealed class ThreadChangeTests : IDisposable
{
    private const string FilePath = "src/Invoice.cs";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "lumen-thread-changes", Guid.NewGuid().ToString("N")[..12]);
    private readonly string _original;

    public ThreadChangeTests()
    {
        Directory.CreateDirectory(_root);
        Git("init", "-q", "-b", "main");
        Git("config", "core.autocrlf", "false");
        Git("config", "user.name", "Contoso Dev");
        Git("config", "user.email", "dev@contoso.invalid");
        Write("README.md", "# Contoso billing\n");
        Commit("base");
        Git("checkout", "-q", "-b", "feature");
        Write(FilePath, Lines(1, 10));
        _original = Commit("Add invoices");
    }

    public void Dispose()
    {
        try
        {
            foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task ALineNoLaterCommitTouchesIsUnchangedAndShownAsContext()
    {
        Write("README.md", "# Contoso billing\n\nMore.\n");
        Commit("Docs");

        ThreadChange change = await FindAsync(Thread(line: 5));

        Assert.False(change.Changed);
        Assert.Null(change.CommitSha);
        Assert.False(change.HistoryRewritten);
        Assert.Equal([3, 4, 5, 6, 7], change.Lines.Select(l => l.OldNumber!.Value));
        Assert.All(change.Lines, l => Assert.Equal(DiffLineKind.Context, l.Kind));
        Assert.Equal("line 5", change.Lines[2].Text);
    }

    [Fact]
    public async Task ALineEditedInTheSecondOfThreeLaterCommitsNamesThatCommit()
    {
        Write("README.md", "# Contoso billing\n\nMore.\n");
        Commit("Docs");
        Write(FilePath, Lines(1, 10).Replace("line 5\n", "line five\n", StringComparison.Ordinal));
        string edit = Commit("Spell out five");
        Write(FilePath, Lines(1, 10).Replace("line 5\n", "line five\n", StringComparison.Ordinal).Replace("line 9\n", "line nine\n", StringComparison.Ordinal));
        Commit("Spell out nine");

        ThreadChange change = await FindAsync(Thread(line: 5));

        Assert.True(change.Changed);
        Assert.Equal(edit, change.CommitSha);
        Assert.Equal("Spell out five", change.CommitHeadline);
        DiffLine removed = Assert.Single(change.Lines, l => l.Kind == DiffLineKind.Removed);
        Assert.Equal((5, "line 5"), (removed.OldNumber!.Value, removed.Text));
        DiffLine added = Assert.Single(change.Lines, l => l.Kind == DiffLineKind.Added);
        Assert.Equal((5, "line five"), (added.NewNumber!.Value, added.Text));
    }

    [Fact]
    public async Task ARemovedLineIsChangedWithNothingInItsPlace()
    {
        Write(FilePath, Lines(1, 10).Replace("line 5\n", "", StringComparison.Ordinal));
        string removal = Commit("Drop five");

        ThreadChange change = await FindAsync(Thread(line: 5));

        Assert.True(change.Changed);
        Assert.Equal(removal, change.CommitSha);
        Assert.Equal("line 5", Assert.Single(change.Lines, l => l.Kind == DiffLineKind.Removed).Text);
        Assert.DoesNotContain(change.Lines, l => l.Kind == DiffLineKind.Added);
    }

    [Fact]
    public async Task LinesShiftedByAnInsertAboveAreStillUnchanged()
    {
        Write(FilePath, "using Contoso;\n\n" + Lines(1, 10));
        Commit("Add a using");
        Write(FilePath, "using Contoso;\n\n" + Lines(1, 10).Replace("line 9\n", "line nine\n", StringComparison.Ordinal));
        Commit("Spell out nine");

        ThreadChange change = await FindAsync(Thread(line: 5));

        Assert.False(change.Changed);
        DiffLine line = Assert.Single(change.Lines, l => l.OldNumber == 5);
        Assert.Equal((DiffLineKind.Context, 7), (line.Kind, line.NewNumber!.Value));
    }

    [Fact]
    public async Task ARangeChangesWhenAnyOfItsLinesDoesAndNotWhenANeighbourDoes()
    {
        Write(FilePath, Lines(1, 10).Replace("line 8\n", "line eight\n", StringComparison.Ordinal));
        Commit("Spell out eight");
        Write(FilePath, Lines(1, 10).Replace("line 8\n", "line eight\n", StringComparison.Ordinal).Replace("line 6\n", "line six\n", StringComparison.Ordinal));
        string six = Commit("Spell out six");

        ThreadChange touched = await FindAsync(Thread(line: 6, startLine: 4));
        ThreadChange neighbour = await FindAsync(Thread(line: 3, startLine: 2));

        Assert.True(touched.Changed);
        Assert.Equal(six, touched.CommitSha);
        Assert.Equal([2, 3, 4, 5, 6, 7, 8], touched.Lines.Where(l => l.OldNumber is not null).Select(l => l.OldNumber!.Value));
        Assert.False(neighbour.Changed);
    }

    [Fact]
    public async Task AMissingOriginalCommitComparesTheLinesGitHubKeptWithTheHead()
    {
        Write(FilePath, Lines(1, 10).Replace("line 5\n", "line five\n", StringComparison.Ordinal));
        Commit("Spell out five");
        string gone = new string('e', 40);

        ThreadChange stillThere = await FindAsync(Thread(line: 4) with { OriginalCommitSha = gone, DiffHunk = "@@ -0,0 +1,4 @@\n+line 1\n+line 2\n+line 3\n+line 4" });
        ThreadChange edited = await FindAsync(Thread(line: 5) with { OriginalCommitSha = gone, DiffHunk = "@@ -0,0 +1,5 @@\n+line 1\n+line 2\n+line 3\n+line 4\n+line 5" });

        Assert.True(stillThere.HistoryRewritten);
        Assert.False(stillThere.Changed);
        Assert.Empty(stillThere.Lines);
        Assert.True(edited.HistoryRewritten);
        Assert.True(edited.Changed);
        Assert.Null(edited.CommitSha);
    }

    [Fact]
    public async Task ABaseSideThreadIsNotTrackedThroughLaterCommits()
    {
        Write(FilePath, Lines(1, 10).Replace("line 5\n", "line five\n", StringComparison.Ordinal));
        Commit("Spell out five");

        ThreadChange change = await FindAsync(Thread(line: 5) with { Side = DiffSide.Left });

        Assert.False(change.Changed);
        Assert.Empty(change.Lines);
    }

    private ReviewThread Thread(int line, int? startLine = null) => new()
    {
        Id = $"T_{line}",
        Path = FilePath,
        OriginalLine = line,
        OriginalStartLine = startLine,
        OriginalCommitSha = _original,
        Comments = [],
    };

    private async Task<ThreadChange> FindAsync(ReviewThread thread)
    {
        LocalReview review = await new GitLocalRepositories(Path.Combine(_root, ".lumen-data"))
            .OpenAsync(new LocalBranchTarget(_root, "main", LocalHeadKind.Branch, "feature"), CancellationToken.None);
        return await ThreadChangeFinder.FindAsync(review.Checkout, thread, review.Checkout.HeadSha, CancellationToken.None);
    }

    private static string Lines(int from, int to) =>
        string.Concat(Enumerable.Range(from, to - from + 1).Select(i => $"line {i}\n"));

    private void Write(string relative, string text)
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
        return Git("rev-parse", "HEAD").Trim();
    }

    private string Git(params string[] args)
    {
        ProcessStartInfo start = new ProcessStartInfo("git")
        {
            WorkingDirectory = _root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return process.ExitCode == 0 ? output.Result : throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error.Result}");
    }
}
