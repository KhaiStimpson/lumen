using Avalonia.Headless.XUnit;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The engine's Deleted slice: every removed file in one place, in a group of its own, marked like any slice.</summary>
public sealed class SliceDeletedFilesTests
{
    /// <summary>The slice tests' slicing plus a Deleted slice holding a changed file the other slices don't.</summary>
    private static async Task<(PullRequestViewModel Pr, Services.FixtureReviewSource Source, string Deleted)> LoadAsync()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        SlicesReady ready = SliceTests.Slices(pr);
        HashSet<string> taken = ready.Slices.SelectMany(s => s.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        string path = pr.Files.First(f => f.Model.Additions + f.Model.Deletions > 0 && !taken.Contains(f.Path)).Path;
        Slice deleted = new() { Id = "s-deleted", Title = "Deleted files", Kind = SliceKind.Deleted };
        deleted.Files.Add(new SliceFile { Path = path, Order = 2, Why = "removed in this change" });
        ready.Slices.Add(deleted);
        ready.Units.Add(new UnitFingerprint { Unit = path, Path = path, Fingerprint = "fp-deleted", OpenLines = 12 });
        source.Publish(new PullRequestEvent { SlicesReady = ready });
        await Fixture.WaitUntilAsync(() => pr.Slices.HasSlices && pr.SelectedFile is not null);
        return (pr, source, path);
    }

    [AvaloniaFact]
    public async Task TheDeletedSliceHasItsOwnGroupAfterTheOtherCodeAndSaysWhatItIs()
    {
        (PullRequestViewModel pr, FixtureReviewSource _, string path) = await LoadAsync();
        try
        {
            Assert.Equal(["Pages", "Shared code", "No changed entry point", "Deleted"], pr.Slices.SliceGroups.Select(g => g.Title));
            SliceViewModel deleted = Assert.Single(pr.Slices.SliceGroups[3].Slices);
            Assert.True(deleted.IsDeleted);
            Assert.False(deleted.IsUnlinked);
            Assert.True(deleted.ShowsCaption);
            Assert.Equal("removed in this change", deleted.Caption);
            Assert.Equal([path], deleted.Files.Select(f => f.Path));

            // It counts as a slice to review, and the first page still opens first.
            Assert.Equal("5", pr.Slices.SliceCountLabel);
            Assert.Equal("Orders / Edit", pr.Slices.CurrentSlice!.Title);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task ItIsMarkedReviewedLikeAnyOtherSlice()
    {
        (PullRequestViewModel pr, FixtureReviewSource source, string path) = await LoadAsync();
        try
        {
            SliceViewModel deleted = pr.Slices.All.Single(s => s.IsDeleted);
            await pr.Slices.OpenSliceFromListAsync(deleted);
            await pr.Slices.MarkSliceReviewedAsync();

            SetMarkedRequest request = Assert.Single(source.MarkRequests);
            Assert.True(request.Marked);
            Assert.Equal([path], request.Units);
            Assert.True(deleted.IsReviewed);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [Fact]
    public void GatheringTestsLeavesADeletedTestInTheDeletedSlice()
    {
        Slice page = new() { Id = "s-p", Title = "Orders / Index", Kind = SliceKind.Feature };
        page.Files.Add(new SliceFile { Path = "Pages/Orders/Index.cshtml" });
        page.Files.Add(new SliceFile { Path = "tests/IndexModelTests.cs" });
        Slice deleted = new() { Id = "s-d", Title = "Deleted files", Kind = SliceKind.Deleted };
        deleted.Files.Add(new SliceFile { Path = "Services/Legacy.cs" });
        deleted.Files.Add(new SliceFile { Path = "tests/LegacyTests.cs" });

        List<Slice> gathered = SlicesViewModel.GatherTests([page, deleted]);

        Assert.Equal(["s-p", "s-d", SlicesViewModel.TestsSliceId], gathered.Select(s => s.Id));
        Assert.Equal(["Services/Legacy.cs", "tests/LegacyTests.cs"], gathered[1].Files.Select(f => f.Path));
        Assert.Equal(["tests/IndexModelTests.cs"], gathered[2].Files.Select(f => f.Path));
    }
}
