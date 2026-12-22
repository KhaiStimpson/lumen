using Lumen.Domain;

namespace Lumen.Triage.Tests;

/// <summary>Malformed and unusual diffs: a pull request's diff is untrusted text, so the parser must never throw or hang.</summary>
public sealed class UnifiedDiffParserHardeningTests
{
    private static string Diff(params string[] lines) => string.Join('\n', lines) + "\n";

    private static string ModifiedFile(params string[] hunk) =>
        Diff(["diff --git a/x.txt b/x.txt", "--- a/x.txt", "+++ b/x.txt", .. hunk]);

    [Theory]
    [InlineData("@@ -2147483648 +1 @@")]
    [InlineData("@@ -1,99999999999 +1 @@")]
    [InlineData("@@ -1 +99999999999999999999 @@")]
    [InlineData("@@ -١ +1 @@")]
    [InlineData("@@ -1 +1,٣ @@")]
    [InlineData("@@ -2147483647,2 +1,1 @@")]
    [InlineData("@@ -1,1 +2147483646,3 @@")]
    public void SkipsAHunkWhoseHeaderNumbersAreOutOfRangeOrNotAsciiDigits(string header)
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(ModifiedFile(header, "-a", "-b", "+c")));

        Assert.Equal("x.txt", file.Path);
        Assert.Empty(file.Hunks);
    }

    [Fact]
    public void BodyLinesOfASkippedHunkDoNotChangeTheFileHeader()
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(ModifiedFile(
            "@@ -99999999999 +1 @@",
            "--- a/elsewhere.txt",
            "+++ b/elsewhere.txt")));

        Assert.Equal("x.txt", file.Path);
        Assert.Empty(file.Hunks);
    }

    [Fact]
    public void AHunkThatEndsExactlyAtTheLargestLineNumberIsKept()
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(ModifiedFile(
            "@@ -2147483646,2 +1,1 @@",
            " a",
            "-b")));

        DiffHunk hunk = Assert.Single(file.Hunks);
        Assert.Equal(
            [
                new DiffLine(DiffLineKind.Context, 2147483646, 1, "a"),
                new DiffLine(DiffLineKind.Removed, 2147483647, null, "b"),
            ],
            hunk.Lines);
    }

    [Fact]
    public void LinesBeyondOneSideOfTheHeaderCountNeverProduceNegativeLineNumbers()
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(ModifiedFile(
            "@@ -2147483647,1 +1,3 @@",
            "-a",
            "-b",
            "-c",
            "+d")));

        DiffHunk hunk = Assert.Single(file.Hunks);
        Assert.All(hunk.Lines, l => Assert.True(l.OldNumber is null or > 0 && l.NewNumber is null or > 0));
        Assert.Equal(
            [
                new DiffLine(DiffLineKind.Removed, 2147483647, null, "a"),
                new DiffLine(DiffLineKind.Added, null, 1, "d"),
            ],
            hunk.Lines);
    }

    [Theory]
    [InlineData("diff --git \"a/\\777\" \"b/\\777\"\n+++ \"b/\\777\"", "\\777")] // an octal escape above a byte stays as text
    [InlineData("diff --git a/x b/x\n+++ \"b/a\\18z\"", "a\\18z")] // so does an incomplete one
    [InlineData("diff --git a/x b/x\n+++ \"b/a\\t\U0001F600.md\"", "a\t\U0001F600.md")] // characters outside the basic plane
    [InlineData("diff --git a/foo b/bar b/foo b/bar\nold mode 100644\nnew mode 100755", "foo b/bar")] // both names contain the separator
    [InlineData("diff --git src/foo.txt src/foo.txt\nold mode 100644\nnew mode 100755", "src/foo.txt")] // no a/ and b/ prefixes
    public void ReadsUnusualPaths(string diff, string path)
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(diff + "\n"));

        Assert.Equal(path, file.Path);
        Assert.Equal(FileChangeKind.Modified, file.Kind);
    }

    [Fact]
    public void AnUnclosedQuoteFollowedByManyBackslashesParsesQuickly()
    {
        string header = "diff --git \"a/" + new string('\\', 5000);

        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(Diff(header, "old mode 100644", "new mode 100755")));

        Assert.Equal("", file.Path);
    }

    [Fact]
    public void SplitsAHeaderWithAnUnquotedOldNameAndAQuotedNewName()
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(Diff(
            "diff --git a/plain.txt \"b/caf\\303\\251.txt\"",
            "similarity index 100%",
            "rename from plain.txt",
            "rename to \"caf\\303\\251.txt\"")));

        Assert.Equal("plain.txt", file.OldPath);
        Assert.Equal("café.txt", file.Path);
        Assert.Equal(FileChangeKind.Renamed, file.Kind);
    }

    [Fact]
    public void ReportsTheSourceOfACopiedFile()
    {
        UnifiedDiffParser.ParsedFile file = Assert.Single(UnifiedDiffParser.Parse(Diff(
            "diff --git a/src/Orig.cs b/src/Copy.cs",
            "similarity index 90%",
            "copy from src/Orig.cs",
            "copy to src/Copy.cs",
            "--- a/src/Orig.cs",
            "+++ b/src/Copy.cs",
            "@@ -1 +1 @@",
            "-class Orig {}",
            "+class Copy {}")));

        Assert.Equal("src/Copy.cs", file.Path);
        Assert.Equal("src/Orig.cs", file.OldPath);
        Assert.Equal(FileChangeKind.Modified, file.Kind);
        Assert.Equal(90, file.Similarity);
        Assert.Single(file.Hunks);
    }
}
