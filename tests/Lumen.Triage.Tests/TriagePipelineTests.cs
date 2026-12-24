using Lumen.Domain;
using Lumen.Triage.Tests.Support;

namespace Lumen.Triage.Tests;

public class TriagePipelineTests
{
    private sealed class Fixed(Func<HunkContext, HunkVerdict?> decide) : IHunkClassifier
    {
        public HunkVerdict? Classify(HunkContext context) => decide(context);
    }

    private static PullRequestSnapshot Snapshot(params string[] diffs) =>
        TestDiffs.Snapshot(string.Concat(diffs));

    [Fact]
    public void UnclaimedHunkInModifiedFileIsBehaviourChange()
    {
        PullRequestSnapshot snapshot = Snapshot(TestDiffs.RewrittenFile("src/Order.cs", "class A { int X() => 1; }", "class A { int X() => 2; }"));

        TriageResult result = TriagePipeline.Default.Run(snapshot);

        HunkTriage hunk = Assert.Single(result.Hunks);
        Assert.Equal(ChangeClass.BehaviourChange, hunk.Class);
        Assert.Equal(FoldKind.Open, hunk.Fold);
        Assert.NotEmpty(hunk.Reasons);
        Assert.Empty(result.Groups);
    }

    [Fact]
    public void WhatIsReadForAFileOrAHunkIsKeptOnlyWhileTriageIsAtIt()
    {
        PullRequestSnapshot snapshot = Snapshot(
            TriageHarness.Diff("src/A.cs", string.Join('\n', Enumerable.Range(0, 30)), string.Join('\n', Enumerable.Range(0, 30)).Replace("2\n", "two\n", StringComparison.Ordinal)),
            TestDiffs.RewrittenFile("src/B.cs", "class B { }", "class B { int X; }"));
        List<string> created = [];
        string Create(string what)
        {
            created.Add(what);
            return what;
        }

        // Two classifiers ask for the same things, as the proofs do.
        IHunkClassifier asks = new Fixed(context =>
        {
            context.Workspace.GetOrAdd("facts", () => Create("run"));
            context.Workspace.GetOrAddForFile(context, "text", () => Create(context.File.Path));
            context.Workspace.GetOrAddForHunk(context, "proof", () => Create($"{context.File.Path}:{context.Hunk.OldStart}"));
            return null;
        });
        new TriagePipeline([asks, asks]).Run(snapshot);
        int first = snapshot.Files[0].Hunks[0].OldStart;

        Assert.Equal(["run", "src/A.cs", $"src/A.cs:{first}", .. snapshot.Files[0].Hunks.Skip(1).Select(h => $"src/A.cs:{h.OldStart}"), "src/B.cs", "src/B.cs:1"], created);
        Assert.True(snapshot.Files[0].Hunks.Count > 1);

        HunkContext one = new(snapshot, snapshot.Files[0], snapshot.Files[0].Hunks[0]);
        HunkContext other = one with { File = snapshot.Files[1], Hunk = snapshot.Files[1].Hunks[0] };
        object Read(HunkContext context) => context.Workspace.GetOrAddForFile(context, "tree", () => new object());
        object before = Read(one);
        Assert.Same(before, Read(one));
        Assert.NotSame(before, Read(other));
        Assert.NotSame(before, Read(one));
    }

    [Fact]
    public void UnclaimedHunkInAddedFileIsNewCode()
    {
        PullRequestSnapshot snapshot = Snapshot(TestDiffs.AddedFile("src/Fresh.cs", "class Fresh { }\nclass Other { }"));

        HunkTriage hunk = Assert.Single(TriagePipeline.Default.Run(snapshot).Hunks);

        Assert.Equal(ChangeClass.NewCode, hunk.Class);
        Assert.Equal(FoldKind.Open, hunk.Fold);
        Assert.Null(hunk.OldStart);
        Assert.Equal(1, hunk.NewStart);
        Assert.Equal(2, hunk.NewEnd);
    }

    [Theory]
    [InlineData("src/Api.g.cs")]
    [InlineData("package-lock.json")]
    [InlineData("src/Data/Migrations/20240101_Init.cs")]
    public void MechanicalFilesBecomeGeneratedSkip(string path)
    {
        PullRequestSnapshot snapshot = Snapshot(TestDiffs.AddedFile(path, "line one\nline two"));

        HunkTriage hunk = Assert.Single(TriagePipeline.Default.Run(snapshot).Hunks);

        Assert.Equal(ChangeClass.Generated, hunk.Class);
        Assert.Equal(FoldKind.Mechanical, hunk.Fold);
        Assert.Equal(snapshot.Files[0].Mechanical.Reason, Assert.Single(hunk.Reasons));
    }

    [Fact]
    public void FirstProofWins()
    {
        PullRequestSnapshot snapshot = Snapshot(TestDiffs.RewrittenFile("src/A.cs", "a", "b"));
        Fixed first = new(_ => new(ChangeClass.Formatting, FoldKind.Mechanical, ["first"]));
        Fixed second = new(_ => new(ChangeClass.Rename, FoldKind.Mechanical, ["second"]));

        HunkTriage hunk = Assert.Single(new TriagePipeline([first, second]).Run(snapshot).Hunks);

        Assert.Equal(ChangeClass.Formatting, hunk.Class);
        Assert.Equal(["first"], hunk.Reasons);
    }

    [Fact]
    public void DecliningClassifierFallsThroughToTheNext()
    {
        PullRequestSnapshot snapshot = Snapshot(TestDiffs.RewrittenFile("src/A.cs", "a", "b"));
        Fixed decline = new(_ => null);
        Fixed claim = new(_ => new(ChangeClass.CommentsOnly, FoldKind.Mechanical, ["comments"]));

        HunkTriage hunk = Assert.Single(new TriagePipeline([decline, claim]).Run(snapshot).Hunks);

        Assert.Equal(ChangeClass.CommentsOnly, hunk.Class);
    }

    [Fact]
    public void ThrowingClassifierProvesNothing()
    {
        PullRequestSnapshot snapshot = Snapshot(TestDiffs.RewrittenFile("src/A.cs", "a", "b"));
        Fixed boom = new(_ => throw new InvalidOperationException("parse error"));

        HunkTriage hunk = Assert.Single(new TriagePipeline([boom]).Run(snapshot).Hunks);

        Assert.Equal(ChangeClass.BehaviourChange, hunk.Class);
        Assert.NotEqual(FoldKind.Mechanical, hunk.Fold);
    }

    [Fact]
    public void SharedGroupClaimsBecomeOneGroupAcrossFiles()
    {
        PullRequestSnapshot snapshot = Snapshot(
            TestDiffs.RewrittenFile("src/A.cs", "Foo x;", "Bar x;"),
            TestDiffs.RewrittenFile("src/B.cs", "Foo y;", "Bar y;"),
            TestDiffs.RewrittenFile("src/C.cs", "other", "changed"));
        Fixed rename = new(c => c.File.Path == "src/C.cs"
            ? null
            : new(ChangeClass.Rename, FoldKind.Mechanical, ["pure rename `Foo`→`Bar`"], new GroupClaim("Foo>Bar", "Renamed `Foo`→`Bar`")));

        TriageResult result = new TriagePipeline([rename]).Run(snapshot);

        TriageGroup group = Assert.Single(result.Groups);
        Assert.Equal("Renamed `Foo`→`Bar`", group.Title);
        Assert.Equal(ChangeClass.Rename, group.Class);
        Assert.Equal(["src/A.cs", "src/B.cs"], group.Members.Select(m => m.Path));
        Assert.All(group.Members, m => Assert.Equal(group.Id, m.GroupId));
        Assert.Null(result.Hunks.Single(h => h.Path == "src/C.cs").GroupId);
    }

    [Fact]
    public void GroupIdsComeFromWhatTheGroupIsNotItsPosition()
    {
        Fixed claim = new(c => new(ChangeClass.Rename, FoldKind.Mechanical, ["r"], new GroupClaim(c.File.Path == "src/A.cs" ? "k1" : "k2", "t")));
        TriageResult both = new TriagePipeline([claim]).Run(Snapshot(TestDiffs.RewrittenFile("src/A.cs", "a", "b"), TestDiffs.RewrittenFile("src/B.cs", "a", "b")));
        TriageResult onlyB = new TriagePipeline([claim]).Run(Snapshot(TestDiffs.RewrittenFile("src/B.cs", "a", "b")));

        Assert.Equal(TriagePipeline.IdFor("k2"), both.Groups.Single(g => g.Members[0].Path == "src/B.cs").Id);
        Assert.Equal(TriagePipeline.IdFor("k2"), Assert.Single(onlyB.Groups).Id);
        Assert.NotEqual(TriagePipeline.IdFor("k1"), TriagePipeline.IdFor("k2"));
    }

    [Fact]
    public void SpansCoverChangedLinesNotContext()
    {
        const string diff = "diff --git a/src/A.cs b/src/A.cs\n" +
            "index 1111111..2222222 100644\n" +
            "--- a/src/A.cs\n" +
            "+++ b/src/A.cs\n" +
            "@@ -8,7 +8,7 @@\n" +
            " ctx1\n ctx2\n ctx3\n" +
            "-old line\n" +
            "+new line\n" +
            " ctx4\n ctx5\n ctx6\n";

        HunkTriage hunk = Assert.Single(TriagePipeline.Default.Run(Snapshot(diff)).Hunks);

        Assert.Equal((11, 11, 11, 11), (hunk.OldStart, hunk.OldEnd, hunk.NewStart, hunk.NewEnd));
        Assert.Equal(2, hunk.ChangedLines);
    }

    [Fact]
    public void EmptySnapshotGivesEmptyResult()
    {
        TriageResult result = TriagePipeline.Default.Run(TestDiffs.Snapshot(Array.Empty<ChangedFile>()));

        Assert.Empty(result.Hunks);
        Assert.Empty(result.Groups);
    }
}
