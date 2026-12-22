using Lumen.Domain;
using Lumen.Engine.Review;
using Lumen.Triage;

namespace Lumen.Engine.Tests;

/// <summary>
/// Literal values, computed outside the code under test: reviewed marks, acknowledgements and links are stored under
/// these, so a change to how they are made silently loses what the reviewer saved.
/// </summary>
public class StoredIdentityTests
{
    private static readonly PullRequestTarget PullRequest = new(new PullRequestKey(new RepositoryRef("acme", "billing"), 42));

    [Fact]
    public void SliceGroupAndFlagIdsKeepTheirValues()
    {
        RedFlag flag = new(FlagKind.RawSql, "src/Orders.cs", DiffSide.Right, 12, "Raw SQL.")
        {
            Member = "Orders.Find",
            NormalisedLine = "db.Query(\"select 1\");",
        };

        Assert.Equal("s3b9ce18d1bd4", Slice.IdFor(SliceKind.Feature, "src/Pages/Orders/Edit.cshtml"));
        Assert.Equal("ge7a8caa86fbb", TriagePipeline.IdFor("rename:Total>Sum"));
        Assert.Equal("ff29ab1e1cf0d", flag.Id);
    }

    [Fact]
    public void AMarksFingerprintKeepsItsValueAndIgnoresSpacing()
    {
        DiffLine added = new(DiffLineKind.Added, null, 3, "int a = 2;");

        Assert.Equal("52c261a46aae1371", ReviewAnalysis.Fingerprint([new(DiffLineKind.Removed, 3, null, "    int  a = 1;"), added]));
        Assert.Equal("52c261a46aae1371", ReviewAnalysis.Fingerprint([new(DiffLineKind.Removed, 9, null, "int a = 1;"), added]));
    }

    [Fact]
    public void TargetsAndTheirStorageKeysKeepTheirForm()
    {
        Assert.Equal("pr:acme/billing#42", PullRequest.Key);
        Assert.Equal("local:c:/repos/shop|main|Branch:feature/x", new LocalBranchTarget(@"C:\repos\shop\", "main", LocalHeadKind.Branch, "feature/x").Key);
        Assert.Equal("local:c:/repos/shop|main|WorkingTree", new LocalBranchTarget("C:/repos/shop", "main", LocalHeadKind.WorkingTree, null).Key);
        Assert.Equal("summary:pr:acme/billing#42", ReviewProgressReader.Key(PullRequest));
        Assert.Equal("units:pr:acme/billing#42:abc", Tracking.FingerprintKey(PullRequest, "abc"));
        Assert.Equal("flags:pr:acme/billing#42:abc", Tracking.FlagsKey(PullRequest, "abc"));
    }
}
