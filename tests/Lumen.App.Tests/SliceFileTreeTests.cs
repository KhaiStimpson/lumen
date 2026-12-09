using Avalonia.Headless.XUnit;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The open slice's files as a tree in the slice list, and where changed tests go.</summary>
public sealed class SliceFileTreeTests
{
    private const string PageTest = "tests/Shop.Tests/EditModelTests.cs";
    private const string UnlinkedTest = "tests/Shop.Tests/CustomerMergerTests.cs";

    /// <summary>The slice tests' slicing, with a test in the page slice (listed first) and one beside unlinked code.</summary>
    private static async Task<PullRequestViewModel> LoadAsync()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        SlicesReady ready = SliceTests.Slices(pr);
        ready.Slices[0].Files.Insert(0, new SliceFile { Path = PageTest, Order = 0, Why = "`EditModelTests` tests `EditModel` (constructs it)" });
        ready.Slices[3].Files.Add(new SliceFile { Path = UnlinkedTest, Order = 0, Why = "`CustomerMergerTests` tests `CustomerMerger`" });
        source.Publish(new PullRequestEvent { SlicesReady = ready });
        await Fixture.WaitUntilAsync(() => pr.Slices.HasSlices && pr.SelectedFile is not null);
        return pr;
    }

    [AvaloniaFact]
    public async Task TheOpenSliceShowsItsFilesAndASecondClickFoldsThemAway()
    {
        PullRequestViewModel pr = await LoadAsync();
        try
        {
            SliceViewModel page = pr.Slices.CurrentSlice!;
            Assert.True(page.IsExpanded);
            Assert.All(pr.Slices.All.Where(s => s != page), s => Assert.False(s.IsExpanded));

            await pr.Slices.OpenSliceFromListAsync(page);
            Assert.False(page.IsExpanded);
            Assert.Same(page, pr.Slices.CurrentSlice);

            await pr.Slices.OpenSliceFromListAsync(page);
            Assert.True(page.IsExpanded);

            SliceViewModel other = pr.Slices.All.Single(s => s.Title == "Orders / Index");
            await pr.Slices.OpenSliceFromListAsync(other);
            Assert.Same(other, pr.Slices.CurrentSlice);
            Assert.True(other.IsExpanded);
            Assert.False(page.IsExpanded);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task TestsAreReadLastUnderTheirOwnHeadingAndTheCurrentFileSaysWhyItIsThere()
    {
        PullRequestViewModel pr = await LoadAsync();
        try
        {
            SliceViewModel page = pr.Slices.CurrentSlice!;
            Assert.Equal(PageTest, page.Files[^1].Path);
            Assert.Equal("4", page.Files[^1].PositionLabel);
            Assert.Equal(3, page.CodeFiles.Count);
            Assert.Equal([PageTest], page.TestFiles.Select(f => f.Path));
            Assert.True(page.HasTestHeading);
            Assert.Equal("Tests · 1", page.TestHeading);

            // The diff opened on the first file in reading order (the code, not the test), and only its row is current.
            SliceFileViewModel current = Assert.Single(page.Files, f => f.IsCurrent);
            Assert.Same(page.Files[0], current);
            Assert.Equal("`EditModel` uses `OrderSummaryDto`", current.WhyLine);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task OneTestsSliceGathersEveryTestAndSwitchingBackRestoresTheGrouping()
    {
        PullRequestViewModel pr = await LoadAsync();
        try
        {
            string reading = pr.SelectedFile!.Path;

            pr.Slices.TestsInOneSlice = true;

            Assert.Equal(["Pages", "Tests", "Shared code", "No changed entry point"], pr.Slices.SliceGroups.Select(g => g.Title));
            SliceViewModel tests = pr.Slices.All.Single(s => s.IsTestsSlice);
            Assert.Equal([UnlinkedTest, PageTest], tests.Files.Select(f => f.Path));
            Assert.All(pr.Slices.All.Where(s => !s.IsTestsSlice), s => Assert.DoesNotContain(s.Files, f => f.IsTest));
            Assert.Equal("every changed test, each saying what it tests", tests.Caption);

            // Regrouping keeps your place.
            Assert.Equal(reading, pr.SelectedFile!.Path);
            Assert.Equal("Orders / Edit", pr.Slices.CurrentSlice!.Title);

            pr.Slices.TestsInOneSlice = false;
            Assert.Equal(["Pages", "Shared code", "No changed entry point"], pr.Slices.SliceGroups.Select(g => g.Title));
            Assert.Contains(pr.Slices.All.Single(s => s.Title == "Orders / Edit").Files, f => f.Path == PageTest);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [Fact]
    public void GatheringTestsDropsASliceLeftEmptyAndLeavesMechanicalOnlyAlone()
    {
        Slice onlyTests = new() { Id = "s-t", Title = "Tests / OrphanTests", Kind = SliceKind.Feature };
        onlyTests.Files.Add(new SliceFile { Path = "tests/OrphanTests.cs" });
        Slice mechanical = new() { Id = "s-m", Title = "Mechanical only", Kind = SliceKind.MechanicalOnly };
        mechanical.Files.Add(new SliceFile { Path = "tests/RenamedTests.cs" });

        List<Slice> gathered = SlicesViewModel.GatherTests([onlyTests, mechanical]);

        Assert.Equal(["s-m", SlicesViewModel.TestsSliceId], gathered.Select(s => s.Id));
        Assert.Equal(["tests/OrphanTests.cs"], gathered[1].Files.Select(f => f.Path));
        Assert.Equal(["tests/RenamedTests.cs"], gathered[0].Files.Select(f => f.Path));
    }
}
