using Avalonia.Headless.XUnit;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The engine's Deleted slice: every removed file in one place, in a group of its own, marked like any slice.</summary>
public sealed class SliceDeletedFilesTests
{
    /// <summary>The slice tests' slicing plus a Deleted slice holding a changed file the other slices don't.</summary>
    private static async Task<(PullRequestViewModel Pr, Services.FixtureReviewSource Source, string Deleted)> LoadAsync()
    {
        var source = Fixture.CreateSource();
        var pr = await Fixture.LoadAsync(source);
        var ready = SliceTests.Slices(pr);
        var taken = ready.Slices.SelectMany(s => s.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var path = pr.Files.First(f => f.Model.Additions + f.Model.Deletions > 0 && !taken.Contains(f.Path)).Path;
        var deleted = new Slice { Id = "s-deleted", Title = "Deleted files", Kind = SliceKind.Deleted };
        deleted.Files.Add(new SliceFile { Path = path, Order = 2, Why = "removed in this change" });
        ready.Slices.Add(deleted);
        ready.Units.Add(new UnitFingerprint { Unit = path, Path = path, Fingerprint = "fp-deleted", OpenLines = 12 });
        source.Publish(new PullRequestEvent { SlicesReady = ready });
        await Fixture.WaitUntilAsync(() => pr.HasSlices && pr.SelectedFile is not null);
        return (pr, source, path);
    }

    [AvaloniaFact]
    public async Task TheDeletedSliceHasItsOwnGroupAfterTheOtherCodeAndSaysWhatItIs()
    {
        var (pr, _, path) = await LoadAsync();
        try
        {
            Assert.Equal(["Pages", "Shared code", "No changed entry point", "Deleted"], pr.SliceGroups.Select(g => g.Title));
            var deleted = Assert.Single(pr.SliceGroups[3].Slices);
            Assert.True(deleted.IsDeleted);
            Assert.False(deleted.IsUnlinked);
            Assert.True(deleted.ShowsCaption);
            Assert.Equal("removed in this change", deleted.Caption);
            Assert.Equal([path], deleted.Files.Select(f => f.Path));

            // It counts as a slice to review, and the first page still opens first.
            Assert.Equal("5", pr.SliceCountLabel);
            Assert.Equal("Contacts / Enrich", pr.CurrentSlice!.Title);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task ItIsMarkedReviewedLikeAnyOtherSlice()
    {
        var (pr, source, path) = await LoadAsync();
        try
        {
            var deleted = pr.Slices.Single(s => s.IsDeleted);
            await pr.OpenSliceFromListAsync(deleted);
            await pr.MarkSliceReviewedAsync();

            var request = Assert.Single(source.MarkRequests);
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
        var page = new Slice { Id = "s-p", Title = "Contacts / Index", Kind = SliceKind.Feature };
        page.Files.Add(new SliceFile { Path = "Pages/Contacts/Index.cshtml" });
        page.Files.Add(new SliceFile { Path = "tests/IndexModelTests.cs" });
        var deleted = new Slice { Id = "s-d", Title = "Deleted files", Kind = SliceKind.Deleted };
        deleted.Files.Add(new SliceFile { Path = "Services/Legacy.cs" });
        deleted.Files.Add(new SliceFile { Path = "tests/LegacyTests.cs" });

        var gathered = PullRequestViewModel.GatherTests([page, deleted]);

        Assert.Equal(["s-p", "s-d", PullRequestViewModel.TestsSliceId], gathered.Select(s => s.Id));
        Assert.Equal(["Services/Legacy.cs", "tests/LegacyTests.cs"], gathered[1].Files.Select(f => f.Path));
        Assert.Equal(["tests/IndexModelTests.cs"], gathered[2].Files.Select(f => f.Path));
    }
}
