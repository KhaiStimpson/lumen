using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.App.Views;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Local branches on the inbox, opening one from the go-to box, and posting controls hidden.</summary>
public sealed class LocalBranchTests
{
    [Fact]
    public void TheGoToBoxTakesACloneFolderWithAnOptionalBranchAndBase()
    {
        string dir = Directory.CreateTempSubdirectory("lumen-local-").FullName;
        try
        {
            LocalBranchRef tree = MainWindowViewModel.TryParseLocal(dir)!;
            LocalBranchRef branch = MainWindowViewModel.TryParseLocal($"{dir}@feature/x")!;
            LocalBranchRef ranged = MainWindowViewModel.TryParseLocal($"\"{dir}@feature/x..develop\"")!;

            Assert.Equal((dir, true, "", ""), (tree.ClonePath, tree.WorkingTree, tree.HeadRef, tree.BaseRef));
            Assert.Equal((false, "feature/x", ""), (branch.WorkingTree, branch.HeadRef, branch.BaseRef));
            Assert.Equal(("feature/x", "develop"), (ranged.HeadRef, ranged.BaseRef));
            Assert.Null(MainWindowViewModel.TryParseLocal("contoso/shop#42"));
            Assert.Null(MainWindowViewModel.TryParseLocal(Path.Combine(dir, "missing")));
            Assert.Null(MainWindowViewModel.TryParseLocal("relative/folder"));
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    [Theory]
    [InlineData(@"\\192.0.2.1\x@main")]
    [InlineData(@"\\192.0.2.1\x")]
    [InlineData("//192.0.2.1/x@main")]
    [InlineData(@"\/192.0.2.1\x")]
    [InlineData(@"\\?\UNC\192.0.2.1\x")]
    [InlineData(@"\\.\pipe\x")]
    public void TheGoToBoxNeverProbesANetworkPath(string reference)
    {
        System.Diagnostics.Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
        LocalBranchRef? local = MainWindowViewModel.TryParseLocal(reference);
        stopwatch.Stop();

        Assert.Null(local);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"took {stopwatch.Elapsed.TotalMilliseconds:F0} ms");
    }

    [AvaloniaFact]
    public async Task TheInboxListsLocalBranchesAndOpensOneReadOnly()
    {
        GrpcLikeReviewSource source = new(Fixture.CreateSource());
        string settingsPath = Path.Combine(Path.GetTempPath(), "lumen-app-tests", $"{Guid.NewGuid():N}.json");
        MainWindowViewModel vm = new(source, new AppSettings(), settingsPath);
        MainWindow window = new() { DataContext = vm };
        window.Show();
        try
        {
            await Fixture.WaitUntilAsync(() => !vm.Home.IsLoading && vm.Home.HasLocalBranches);
            ObservableCollection<LocalBranchItemViewModel> local = vm.Home.LocalBranches;
            Assert.Equal(2, local.Count);
            Assert.Equal("feature/ai-change", local[0].Title);
            Assert.Equal("C:/work/contoso-shop · against main", local[0].Detail);
            Assert.Equal("3,101 changed → 2,342 to read", local[0].ShrinkLabel);
            Assert.Equal("claude/refactor-pricing-rules", local[1].Title);
            Assert.Equal("Not analysed yet", local[1].ShrinkLabel);
            Assert.Equal(["feature/ai-change", "claude/refactor-pricing-rules"], vm.Home.VisibleRows.Where(r => r.IsLocal).Select(r => r.Title));

            await vm.Home.OpenLocalItemCommand.ExecuteAsync(local[1]);

            WatchPullRequestRequest request = Assert.Single(source.WatchRequests);
            Assert.Equal(("C:/Dev/work/billing", "claude/refactor-pricing-rules", "develop", false),
                (request.Local.ClonePath, request.Local.HeadRef, request.Local.BaseRef, request.Local.WorkingTree));
            Assert.True(vm.PullRequest!.IsLocal);
            Assert.False(vm.PullRequest.CanPost);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task TheRecordedLocalReviewShowsSlicesFlagsAndWhatChangedSinceTheLastLook()
    {
        FixtureReviewSource source = new(Path.Combine(AppContext.BaseDirectory, "fixtures", "razor-pages-app-local"));
        LocalBranchRef local = new() { ClonePath = "C:/work/contoso-shop", BaseRef = "main", HeadRef = "feature/ai-change" };
        PullRequestViewModel pr = new(source, new WatchPullRequestRequest { Local = local });
        pr.Start();
        try
        {
            await Fixture.WaitUntilAsync(() => !pr.IsAnalysing && pr.Slices.HasSlices);
            Assert.True(pr.IsLocal);
            Assert.False(pr.CanPost);
            // Nine pages changed; the two that changed only themselves are read together. Shared code is named groups.
            Assert.Equal(8, pr.Slices.SliceGroups.SelectMany(g => g.Slices).Count(s => s.Kind == SliceKind.Feature));
            Assert.Equal(["Pages", "Shared code", "No changed entry point", "Supporting files", "Nothing to read"], pr.Slices.SliceGroups.Select(g => g.Title));
            Assert.Contains(pr.Slices.All, s => s.IsShared && s.Title.StartsWith("OrderService and ", StringComparison.Ordinal) && s.Caption.StartsWith("used by ", StringComparison.Ordinal));
            Assert.Contains(pr.Slices.All, s => s.IsSupporting && s.Title == "Site-wide and startup");
            Assert.Contains("OrderService and ", pr.Slices.All.Single(s => s.Title == "Orders / Edit").UsesSuffix, StringComparison.Ordinal);
            Assert.Equal(17, pr.Slices.Flags.Count);

            // Orders / Edit was marked before the follow-up push touched it.
            SliceViewModel edit = pr.Slices.SliceGroups.SelectMany(g => g.Slices).Single(s => s.Title == "Orders / Edit");
            await Fixture.WaitUntilAsync(() => edit.ChangedSinceMark);
            Assert.Equal("Changed after review", edit.StateLabel);

            // The follow-up commit: three files, two flags fixed and one new.
            pr.Slices.ShowSinceLastLook = true;
            await Fixture.WaitUntilAsync(() => pr.Slices.FixedFlags.Count > 0);
            Assert.Equal(2, pr.Slices.FixedFlags.Count);
            Assert.Single(pr.Slices.Flags, f => f.ChangeLabel == "New");
            Assert.False(pr.Slices.IsHistoryRewritten);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task ALocalSnapshotHidesPostingAndUsesTheEnginesRef()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        LocalBranchRef local = new() { ClonePath = "C:/Dev/work/contoso-shop", BaseRef = "main", WorkingTree = true };
        PullRequestViewModel pr = new(source, new WatchPullRequestRequest { Local = local });
        try
        {
            Assert.Equal("working tree vs main", pr.Title);
            PullRequestRef synthetic = new() { Owner = "local", Name = "contoso-shop-1a2b3c4d", Number = 0 };
            await pr.ApplyAsync(new PullRequestEvent
            {
                Snapshot = new PullRequestSnapshot
                {
                    PullRequest = synthetic,
                    Title = "feature/x (working tree) vs main",
                    State = "local",
                    Local = local,
                    TargetKey = "local:c:/Dev/work/contoso-shop|main|WorkingTree",
                    Files = { new ChangedFileSummary { Path = "src/A.cs", Additions = 3 } },
                },
            });

            Assert.Same(synthetic, pr.Ref);
            Assert.True(pr.IsLocal);
            Assert.False(pr.CanPost);
            Assert.Equal("Local", pr.NumberLabel);
            Assert.Equal("Local branch", pr.ReviewKindLabel);
            Assert.Equal("Read-only", pr.StateLabel);

            // Viewed ticks are GitHub's; a local branch never sends one.
            await pr.ToggleViewedCommand.ExecuteAsync(pr.Files[0]);
            Assert.False(pr.Files[0].IsViewed);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [Fact]
    public void InboxRowsShowChangedAloneUntilAnalysedAndMarkAMovedHead()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        InboxItemViewModel Row(ReviewProgress? progress) =>
            new(new InboxItem { PullRequest = Fixture.PullRequest, Additions = 4000, Deletions = 212, Progress = progress }, now);

        InboxItemViewModel fresh = Row(null);
        InboxItemViewModel analysed = Row(new ReviewProgress { Analysed = true, ChangedLines = 4212, ToReadLines = 1180, SlicesTotal = 8, SlicesReviewed = 3 });
        InboxItemViewModel moved = Row(new ReviewProgress { Analysed = true, ChangedLines = 4212, ToReadLines = 1180, OutOfDate = true });
        InboxItemViewModel done = Row(new ReviewProgress { Analysed = true, ChangedLines = 36, ToReadLines = 22, SlicesTotal = 1, SlicesReviewed = 1 });

        Assert.Equal(("4,212 changed", false, ""), (fresh.ShrinkLabel, fresh.IsOutOfDate, fresh.SlicesLabel));
        Assert.Equal(("4,212 changed → 1,180 to read", false, "3 of 8 slices reviewed"), (analysed.ShrinkLabel, analysed.IsOutOfDate, analysed.SlicesLabel));
        Assert.True(moved.IsOutOfDate);
        Assert.Equal("✓ 1 of 1 slices reviewed", done.SlicesLabel);
    }
}
