using Lumen.Domain;

namespace Lumen.Triage.Tests;

public sealed class UnifiedDiffParserTests
{
    private static string Diff(params string[] lines) => string.Join('\n', lines) + "\n";

    [Fact]
    public void ParsesModifiedFileWithLineNumbers()
    {
        string diff = Diff(
            "diff --git a/src/Foo.cs b/src/Foo.cs",
            "index 83db48f..bf269f4 100644",
            "--- a/src/Foo.cs",
            "+++ b/src/Foo.cs",
            "@@ -10,4 +10,5 @@ public class Foo",
            " context10",
            "-removed11",
            "+added11",
            "+added12",
            " context12",
            " context13");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal("src/Foo.cs", file.Path);
        Assert.Null(file.OldPath);
        Assert.Equal(FileChangeKind.Modified, file.Kind);
        Assert.False(file.IsBinary);
        Assert.Equal(2, file.Additions);
        Assert.Equal(1, file.Deletions);

        DiffHunk hunk = Assert.Single(file.Hunks);
        Assert.Equal((10, 4, 10, 5), (hunk.OldStart, hunk.OldCount, hunk.NewStart, hunk.NewCount));
        Assert.Equal("@@ -10,4 +10,5 @@ public class Foo", hunk.Header);
        Assert.Equal(
            [
                new DiffLine(DiffLineKind.Context, 10, 10, "context10"),
                new DiffLine(DiffLineKind.Removed, 11, null, "removed11"),
                new DiffLine(DiffLineKind.Added, null, 11, "added11"),
                new DiffLine(DiffLineKind.Added, null, 12, "added12"),
                new DiffLine(DiffLineKind.Context, 12, 13, "context12"),
                new DiffLine(DiffLineKind.Context, 13, 14, "context13"),
            ],
            hunk.Lines);
    }

    [Fact]
    public void ParsesMultipleHunksIndependently()
    {
        string diff = Diff(
            "diff --git a/a.txt b/a.txt",
            "--- a/a.txt",
            "+++ b/a.txt",
            "@@ -1,2 +1,2 @@",
            "-one",
            "+ONE",
            " two",
            "@@ -20,2 +20,3 @@ section",
            " twenty",
            "+inserted",
            " twentyone");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal(2, file.Hunks.Count);
        Assert.Equal([1, 2], file.Hunks[0].Lines.Where(l => l.NewNumber is not null).Select(l => l.NewNumber!.Value));
        Assert.Equal(
            [
                new DiffLine(DiffLineKind.Context, 20, 20, "twenty"),
                new DiffLine(DiffLineKind.Added, null, 21, "inserted"),
                new DiffLine(DiffLineKind.Context, 21, 22, "twentyone"),
            ],
            file.Hunks[1].Lines);
    }

    [Fact]
    public void ParsesSeveralFilesInOneDiff()
    {
        string diff = Diff(
            "diff --git a/a.cs b/a.cs",
            "--- a/a.cs",
            "+++ b/a.cs",
            "@@ -1 +1 @@",
            "-x",
            "+y",
            "diff --git a/b.cs b/b.cs",
            "--- a/b.cs",
            "+++ b/b.cs",
            "@@ -3 +3,2 @@",
            " z",
            "+w");

        IReadOnlyList<UnifiedDiffParser.ParsedFile> files = UnifiedDiffParser.Parse(diff);

        Assert.Equal(["a.cs", "b.cs"], files.Select(f => f.Path));
        Assert.Equal(4, files[1].Hunks[0].Lines[1].NewNumber);
    }

    [Fact]
    public void ParsesAddedFile()
    {
        string diff = Diff(
            "diff --git a/src/New.cs b/src/New.cs",
            "new file mode 100644",
            "index 0000000..e69de29",
            "--- /dev/null",
            "+++ b/src/New.cs",
            "@@ -0,0 +1,3 @@",
            "+line1",
            "+line2",
            "+line3");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal("src/New.cs", file.Path);
        Assert.Null(file.OldPath);
        Assert.Equal(FileChangeKind.Added, file.Kind);
        Assert.Equal(3, file.Additions);
        Assert.Equal([1, 2, 3], file.Hunks[0].Lines.Select(l => l.NewNumber!.Value));
        Assert.All(file.Hunks[0].Lines, l => Assert.Null(l.OldNumber));
    }

    [Fact]
    public void ParsesDeletedFile()
    {
        string diff = Diff(
            "diff --git a/src/Old.cs b/src/Old.cs",
            "deleted file mode 100644",
            "index e69de29..0000000",
            "--- a/src/Old.cs",
            "+++ /dev/null",
            "@@ -1,2 +0,0 @@",
            "-line1",
            "-line2");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal("src/Old.cs", file.Path);
        Assert.Equal("src/Old.cs", file.OldPath);
        Assert.Equal(FileChangeKind.Deleted, file.Kind);
        Assert.Equal(2, file.Deletions);
        Assert.Equal([1, 2], file.Hunks[0].Lines.Select(l => l.OldNumber!.Value));
    }

    [Fact]
    public void ParsesPureRename()
    {
        string diff = Diff(
            "diff --git a/src/Old.cs b/src/New.cs",
            "similarity index 100%",
            "rename from src/Old.cs",
            "rename to src/New.cs");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal("src/New.cs", file.Path);
        Assert.Equal("src/Old.cs", file.OldPath);
        Assert.Equal(FileChangeKind.Renamed, file.Kind);
        Assert.Equal(100, file.Similarity);
        Assert.Empty(file.Hunks);
    }

    [Fact]
    public void ParsesRenameWithEdits()
    {
        string diff = Diff(
            "diff --git a/src/Old.cs b/src/Sub/New.cs",
            "similarity index 90%",
            "rename from src/Old.cs",
            "rename to src/Sub/New.cs",
            "index 1..2 100644",
            "--- a/src/Old.cs",
            "+++ b/src/Sub/New.cs",
            "@@ -1 +1 @@",
            "-a",
            "+b");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal("src/Sub/New.cs", file.Path);
        Assert.Equal("src/Old.cs", file.OldPath);
        Assert.Equal(FileChangeKind.Renamed, file.Kind);
        Assert.Equal(90, file.Similarity);
        Assert.Equal((1, 1), (file.Additions, file.Deletions));
    }

    [Fact]
    public void IgnoresNoNewlineMarkers()
    {
        string diff = Diff(
            "diff --git a/a.txt b/a.txt",
            "--- a/a.txt",
            "+++ b/a.txt",
            "@@ -1,2 +1,2 @@",
            " first",
            "-old",
            "\\ No newline at end of file",
            "+new",
            "\\ No newline at end of file");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal(
            [
                new DiffLine(DiffLineKind.Context, 1, 1, "first"),
                new DiffLine(DiffLineKind.Removed, 2, null, "old"),
                new DiffLine(DiffLineKind.Added, null, 2, "new"),
            ],
            file.Hunks[0].Lines);
    }

    [Fact]
    public void HunkHeaderWithoutCountsDefaultsToOne()
    {
        string diff = Diff(
            "diff --git a/a.txt b/a.txt",
            "--- a/a.txt",
            "+++ b/a.txt",
            "@@ -1 +1 @@",
            "-x",
            "+y");

        DiffHunk hunk = Assert.Single(Assert.Single(UnifiedDiffParser.Parse(diff)).Hunks);

        Assert.Equal((1, 1, 1, 1), (hunk.OldStart, hunk.OldCount, hunk.NewStart, hunk.NewCount));
        Assert.Equal(2, hunk.Lines.Count);
    }

    [Fact]
    public void RemovedAndAddedLinesThatLookLikeFileHeadersStayInTheHunk()
    {
        // "--- x" is a removed line whose content is "-- x" (e.g. a SQL comment); "+++ y" is an added "++ y".
        string diff = Diff(
            "diff --git a/db.sql b/db.sql",
            "--- a/db.sql",
            "+++ b/db.sql",
            "@@ -1,2 +1,2 @@",
            "--- old comment",
            "+++ new comment",
            " select 1;");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal("db.sql", file.Path);
        Assert.Null(file.OldPath);
        Assert.Equal(
            [
                new DiffLine(DiffLineKind.Removed, 1, null, "-- old comment"),
                new DiffLine(DiffLineKind.Added, null, 1, "++ new comment"),
                new DiffLine(DiffLineKind.Context, 2, 2, "select 1;"),
            ],
            file.Hunks[0].Lines);
    }

    [Fact]
    public void LinesAfterAClosedHunkAreNotAddedToIt()
    {
        string diff = Diff(
            "diff --git a/a.txt b/a.txt",
            "--- a/a.txt",
            "+++ b/a.txt",
            "@@ -1 +1 @@",
            "-x",
            "+y",
            "+stray");

        DiffHunk hunk = Assert.Single(Assert.Single(UnifiedDiffParser.Parse(diff)).Hunks);

        Assert.Equal(2, hunk.Lines.Count);
    }

    [Fact]
    public void ToleratesTrailingEmptyLineAndCrLf()
    {
        string diff = "diff --git a/a.txt b/a.txt\r\n--- a/a.txt\r\n+++ b/a.txt\r\n@@ -1,1 +1,2 @@\r\n a\r\n+b\r\n\r\n";

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal(
            [
                new DiffLine(DiffLineKind.Context, 1, 1, "a"),
                new DiffLine(DiffLineKind.Added, null, 2, "b"),
            ],
            file.Hunks[0].Lines);
    }

    [Fact]
    public void EmptyInputProducesNoFiles()
    {
        Assert.Empty(UnifiedDiffParser.Parse(""));
        Assert.Empty(UnifiedDiffParser.Parse("\n"));
    }

    [Fact]
    public void ParsesBinaryFile()
    {
        string diff = Diff(
            "diff --git a/img/logo.png b/img/logo.png",
            "new file mode 100644",
            "index 0000000..abcdef0",
            "Binary files /dev/null and b/img/logo.png differ");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.Equal("img/logo.png", file.Path);
        Assert.True(file.IsBinary);
        Assert.Equal(FileChangeKind.Added, file.Kind);
        Assert.Empty(file.Hunks);
    }

    [Fact]
    public void ParsesGitBinaryPatch()
    {
        string diff = Diff(
            "diff --git a/img/logo.png b/img/logo.png",
            "index 1111111..2222222 100644",
            "GIT binary patch",
            "literal 10",
            "zcmV+b0RR91",
            "",
            "literal 8",
            "zcmV+b0RR91",
            "");

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));

        Assert.True(file.IsBinary);
        Assert.Equal(FileChangeKind.Modified, file.Kind);
        Assert.Empty(file.Hunks);
    }

    [Theory]
    [InlineData("src/My File.cs", "src/My File.cs")]
    [InlineData("docs/caf\\303\\251.md", "docs/café.md")]
    public void DecodesQuotedPaths(string quoted, string path)
    {
        string text = Diff($"diff --git \"a/{quoted}\" \"b/{quoted}\"", $"--- \"a/{quoted}\"", $"+++ \"b/{quoted}\"", "@@ -1 +1 @@", "-x", "+y");
        string binary = Diff($"diff --git \"a/{quoted}\" \"b/{quoted}\"", "index 1111111..2222222 100644", $"Binary files \"a/{quoted}\" and \"b/{quoted}\" differ");

        Assert.Equal((path, false), Read(text));

        // Without --- and +++ lines the path comes from the git header.
        Assert.Equal((path, true), Read(binary));

        static (string Path, bool IsBinary) Read(string diff)
        {
            UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff));
            return (file.Path, file.IsBinary);
        }
    }

    [Fact]
    public void DecodesQuotedRenamePathsWithoutHunks()
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(Diff(
            "diff --git \"a/docs/caf\\303\\251.md\" \"b/docs/th\\303\\251.md\"",
            "similarity index 100%",
            "rename from \"docs/caf\\303\\251.md\"",
            "rename to \"docs/th\\303\\251.md\"")));

        Assert.Equal("docs/café.md", file.OldPath);
        Assert.Equal("docs/thé.md", file.Path);
        Assert.Equal(FileChangeKind.Renamed, file.Kind);
    }

    [Fact]
    public void ChangedFileExposesDiffLinesForAnchoring()
    {
        IReadOnlyList<ChangedFile> files = ChangedFiles.FromUnifiedDiff(Diff(
            "diff --git a/a.cs b/a.cs",
            "--- a/a.cs",
            "+++ b/a.cs",
            "@@ -5,3 +5,3 @@",
            " five",
            "-six",
            "+SIX",
            " seven"));

        ChangedFile file = Assert.Single(files);

        Assert.Equal([6], file.AddedLines());
        Assert.True(file.ContainsNewLine(5));
        Assert.True(file.ContainsNewLine(7));
        Assert.False(file.ContainsNewLine(8));
    }

    [Fact]
    public void AFileReplacedByASymlinkIsOneModifiedFile()
    {
        ChangedFile file = Assert.Single(ChangedFiles.FromUnifiedDiff(
            "diff --git a/run.sh b/run.sh\ndeleted file mode 100644\nindex 1111111..0000000\n--- a/run.sh\n+++ /dev/null\n@@ -1,2 +0,0 @@\n-one\n-two\n"
            + "diff --git a/run.sh b/run.sh\nnew file mode 120000\nindex 0000000..2222222\n--- /dev/null\n+++ b/run.sh\n@@ -0,0 +1,1 @@\n+../elsewhere\n\\ No newline at end of file\n"));

        Assert.Equal(FileChangeKind.Modified, file.Kind);
        Assert.Equal((1, 2), (file.Additions, file.Deletions));
        DiffHunk hunk = Assert.Single(file.Hunks);
        Assert.Equal((1, 2, 1, 1), (hunk.OldStart, hunk.OldCount, hunk.NewStart, hunk.NewCount));
        Assert.Equal("@@ -1,2 +1,1 @@", hunk.Header);
    }
}
