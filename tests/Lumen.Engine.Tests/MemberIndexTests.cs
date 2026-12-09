using Lumen.Analysis;
using Lumen.Domain;
using Lumen.Engine.Mapping;
using Lumen.Engine.Overhaul;
using Lumen.Repository;
using Lumen.Roslyn.Slicing;
using Lumen.TestSupport;

namespace Lumen.Engine.Tests;

/// <summary>
/// A head whose slices come from the cache skips reading the whole repository: its reviewed-mark units are worked out
/// from only the large changed files. They must be the same units the whole repository's index gives.
/// </summary>
public sealed class MemberIndexTests : IDisposable
{
    private readonly FixtureRepository _repo = FixtureRepository.Create();
    private readonly string _data = Path.Combine(Path.GetTempPath(), $"lumen-test-{Guid.NewGuid():N}");

    [Theory]
    [InlineData(5)]
    [InlineData(40)]
    [InlineData(150)]
    public async Task TheLargeChangedFilesAloneGiveTheSameUnitsAsTheWholeRepository(int memberUnitLines)
    {
        LocalBranchTarget target = ProtoMapper.FromProto(new Contracts.LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch });
        LocalReview local = await new GitLocalRepositories(_data).OpenAsync(target, CancellationToken.None);
        IPullRequestCheckout checkout = local.Checkout;
        IReadOnlyList<ChangedFile> files = ChangedFiles.FromUnifiedDiff(await checkout.GetDiffAsync(CancellationToken.None), ReviewSettings.Default.MechanicalPaths);
        PullRequestMetadata metadata = new PullRequestMetadata("t", "a", "local", false, "main", "head", "", null, DateTimeOffset.UnixEpoch);
        PullRequestSnapshot snapshot = new PullRequestSnapshot(new PullRequestKey(new RepositoryRef("local", "fixture"), 1), checkout.BaseSha, checkout.HeadSha, checkout.MergeBaseSha, metadata, files, []);

        RepositoryIndex whole = await OverhaulAnalysis.BuildIndexAsync(checkout, CancellationToken.None);
        RepositoryIndex members = await OverhaulAnalysis.MemberIndexAsync(snapshot, checkout, memberUnitLines, CancellationToken.None);

        Dictionary<string, UnitFingerprint> expected = OverhaulAnalysis.Units(snapshot, null, whole, memberUnitLines);
        Dictionary<string, UnitFingerprint> actual = OverhaulAnalysis.Units(snapshot, null, members, memberUnitLines);
        Assert.Equal(expected.OrderBy(kv => kv.Key, StringComparer.Ordinal), actual.OrderBy(kv => kv.Key, StringComparer.Ordinal));
        if (memberUnitLines == 5)
        {
            // The low threshold does split some files by member, so the comparison covers that path.
            Assert.Contains(expected.Keys, k => k.Contains("::", StringComparison.Ordinal));
        }
    }

    public void Dispose()
    {
        _repo.Dispose();
        try
        {
            Directory.Delete(_data, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
