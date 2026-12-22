using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The slice list, one slice at a time in reading order, marks, and the fallback.</summary>
public sealed class SliceTests
{
    /// <summary>A small slicing of the contoso/shop#42 recording: one page slice, Shared and Unlinked.</summary>
    internal static SlicesReady Slices(PullRequestViewModel pr)
    {
        List<string> files = pr.Files.Where(f => !f.IsMechanical && f.Model.Additions + f.Model.Deletions > 0).Select(f => f.Path).ToList();
        SlicesReady ready = new() { DurationMs = 12 };
        Slice page = new() { Id = "s-page", Title = "Orders / Edit", Kind = SliceKind.Feature, SeedPath = files[0] };
        page.Files.Add(new SliceFile { Path = files[2], Order = 0, Why = "`EditModel` uses `OrderSummaryDto`" });
        page.Files.Add(new SliceFile { Path = files[1], Order = 2, Why = "`EditModel` injects `IOrderService` → `OrderService`" });
        page.Files.Add(new SliceFile { Path = files[0], Order = 3, Why = "page `Orders/Edit`" });
        Slice other = new() { Id = "s-other", Title = "Orders / Index", Kind = SliceKind.Feature, SeedPath = files[3] };
        other.Files.Add(new SliceFile { Path = files[3], Order = 3, Why = "page `Orders/Index`" });
        Slice shared = new() { Id = "s-shared", Title = "Shared", Kind = SliceKind.Shared };
        shared.Files.Add(new SliceFile { Path = files[4], Order = 2, Why = "used by 3 slices" });
        Slice unlinked = new() { Id = "s-unlinked", Title = "Unlinked · nothing uses it", Kind = SliceKind.UnlinkedUnused };
        unlinked.Files.Add(new SliceFile { Path = files[5], Order = 2, Why = "nothing uses it" });
        ready.Slices.AddRange([page, other, shared, unlinked]);
        ready.Edges.Add(new SliceEdge { From = files[0], To = files[1], Reason = "`EditModel` injects `IOrderService` → `OrderService`" });
        ready.Units.AddRange(files.Take(6).Select(f => new UnitFingerprint { Unit = f, Path = f, Fingerprint = "fp-" + f.Length, OpenLines = 10 }));
        return ready;
    }

    [AvaloniaFact]
    public async Task ANoteAboveTheSlicesSaysWhatTheyMiss()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        try
        {
            SlicesReady ready = Slices(pr);
            ready.Notice = "2 TypeScript files could not be read, so their links are missing from these slices.";
            source.Publish(new PullRequestEvent { SlicesReady = ready });
            await Fixture.WaitUntilAsync(() => pr.Slices.SliceNotice is not null);
            Assert.Equal(ready.Notice, pr.Slices.SliceNotice);
            Assert.True(pr.Slices.HasSlices);

            source.Publish(new PullRequestEvent { SlicesReady = Slices(pr) });
            await Fixture.WaitUntilAsync(() => pr.Slices.SliceNotice is null);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task SharedGroupsCodeGroupsAndSupportingFilesEachHaveTheirHeadingAndSayWhatTheyAre()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        try
        {
            // What slicer/4 sends: a shared group named after its top file, a group no page reaches, a supporting group.
            SlicesReady ready = Slices(pr);
            List<string> files = pr.Files.Where(f => !f.IsMechanical && f.Model.Additions + f.Model.Deletions > 0).Select(f => f.Path).ToList();
            Slice shared = ready.Slices.Single(s => s.Id == "s-shared");
            shared.Title = "OrderQueue and 1 more";
            shared.Caption = "used by Orders / Edit and Orders / Index";
            ready.Slices.Single(s => s.Id == "s-page").Uses.Add("s-shared");
            Slice unlinked = ready.Slices.Single(s => s.Id == "s-unlinked");
            Slice group = new() { Id = "s-group", Title = "ImportWorker and 2 more", Kind = SliceKind.Group, Caption = "reached from page `Orders/Import`, unchanged" };
            group.Files.Add(new SliceFile { Path = files[5], Order = 2, Why = "reached from page `Orders/Import`, unchanged" });
            Slice docs = new() { Id = "s-docs", Title = "Docs", Kind = SliceKind.Supporting, Caption = "documentation" };
            docs.Files.Add(new SliceFile { Path = files[6], Order = 7, Why = "documentation" });
            ready.Slices.Remove(unlinked);
            ready.Slices.AddRange([group, docs]);
            ready.Units.Add(new UnitFingerprint { Unit = files[6], Path = files[6], Fingerprint = "fp-docs", OpenLines = 4 });
            source.Publish(new PullRequestEvent { SlicesReady = ready });
            await Fixture.WaitUntilAsync(() => pr.Slices.HasSlices && pr.SelectedFile is not null);

            Assert.Equal(["Pages", "Shared code", "No changed entry point", "Supporting files"], pr.Slices.SliceGroups.Select(g => g.Title));

            // The first page still opens first, and says which shared group it also uses.
            Assert.Equal("Orders / Edit", pr.Slices.CurrentSlice!.Title);
            Assert.Equal(" · also uses OrderQueue and 1 more (shared, read once)", pr.Slices.CurrentSlice.UsesSuffix);
            Assert.Equal("", pr.Slices.All.Single(s => s.Id == "s-other").UsesSuffix);

            // Each says what it is in the slicer's own words.
            SliceViewModel sharedSlice = pr.Slices.All.Single(s => s.IsShared);
            Assert.Equal("used by Orders / Edit and Orders / Index", sharedSlice.Caption);
            Assert.True(sharedSlice.ShowsCaption);
            SliceViewModel groupSlice = pr.Slices.All.Single(s => s.IsGroup);
            Assert.Equal("reached from page `Orders/Import`, unchanged", groupSlice.Caption);
            Assert.False(groupSlice.IsUnlinked);
            SliceViewModel docsSlice = pr.Slices.All.Single(s => s.IsSupporting);
            Assert.Equal("documentation", docsSlice.Caption);

            // Next slice follows the headings: pages, shared code, the group, supporting files.
            Assert.Equal(["s-page", "s-other", "s-shared", "s-group", "s-docs"], pr.Slices.All.Select(s => s.Id));
            Assert.Equal("5", pr.Slices.SliceCountLabel);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    private static async Task<(PullRequestViewModel Pr, Services.FixtureReviewSource Source)> LoadSlicedAsync()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        source.Publish(new PullRequestEvent { SlicesReady = Slices(pr) });
        await Fixture.WaitUntilAsync(() => pr.Slices.HasSlices && pr.SelectedFile is not null);
        return (pr, source);
    }

    [AvaloniaFact]
    public async Task SlicesBecomeTheLeftPaneWithTheFirstPageOpenInReadingOrder()
    {
        (PullRequestViewModel pr, FixtureReviewSource _) = await LoadSlicedAsync();
        try
        {
            Assert.True(pr.Slices.HasSlices);
            Assert.False(pr.ShowsFileTree);
            Assert.Equal(["Pages", "Shared code", "No changed entry point"], pr.Slices.SliceGroups.Select(g => g.Title));
            Assert.Equal("Orders / Edit", pr.Slices.CurrentSlice!.Title);
            Assert.Equal(pr.Slices.CurrentSlice.Files[0].Path, pr.SelectedFile!.Path);
            Assert.Equal("1", pr.Slices.CurrentSliceFile!.PositionLabel);
            Assert.Equal("`EditModel` uses `OrderSummaryDto`", pr.Slices.CurrentSliceFile.Why);
            Assert.Equal("4", pr.Slices.SliceCountLabel);
            Assert.Contains("0 of 4 slices reviewed", pr.Slices.SliceProgressLabel, StringComparison.Ordinal);

            // The file tree is one toggle away.
            pr.ToggleFileList();
            Assert.True(pr.ShowsFileTree);
            pr.ToggleFileList();
            Assert.False(pr.ShowsFileTree);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task NextFileFollowsTheReadingOrderAndCarriesOnIntoTheNextSlice()
    {
        (PullRequestViewModel pr, FixtureReviewSource _) = await LoadSlicedAsync();
        try
        {
            List<string> order = pr.Slices.CurrentSlice!.Files.Select(f => f.Path).ToList();
            await pr.NextFileAsync();
            Assert.Equal(order[1], pr.SelectedFile!.Path);
            Assert.Equal("2 of 3", pr.FilePositionLabel);
            await pr.NextFileAsync();
            await pr.NextFileAsync();
            Assert.Equal("Orders / Index", pr.Slices.CurrentSlice!.Title);

            await pr.PreviousFileAsync();
            Assert.Equal("Orders / Edit", pr.Slices.CurrentSlice!.Title);
            Assert.Equal(order[^1], pr.SelectedFile!.Path);

            await pr.Slices.NextSliceAsync();
            await pr.Slices.NextSliceAsync();
            Assert.Equal("Shared", pr.Slices.CurrentSlice!.Title);
            await pr.Slices.PreviousSliceAsync();
            Assert.Equal("Orders / Index", pr.Slices.CurrentSlice!.Title);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task MarkReviewedMarksEveryUnitAndAPushThatChangesOneClearsOnlyItsSlice()
    {
        (PullRequestViewModel pr, FixtureReviewSource source) = await LoadSlicedAsync();
        try
        {
            SliceViewModel slice = pr.Slices.CurrentSlice!;
            await pr.Slices.MarkSliceReviewedAsync();

            SetMarkedRequest request = Assert.Single(source.MarkRequests);
            Assert.True(request.Marked);
            Assert.Equal(slice.Files.Select(f => f.Path).Order(), request.Units.Order());
            Assert.True(slice.IsReviewed);
            Assert.Equal("✓ Reviewed", slice.StateLabel);
            Assert.Equal("Orders / Index", pr.Slices.CurrentSlice!.Title);
            Assert.Contains("1 of 4 slices reviewed", pr.Slices.SliceProgressLabel, StringComparison.Ordinal);

            // A push changes one of its files: that file's fingerprint no longer matches, so the slice says so.
            MarksUpdated marks = new();
            marks.Marks.AddRange(request.Units.Select((u, i) => new ReviewMark { Unit = u, Fingerprint = i == 0 ? "stale" : "fp-" + u.Length }));
            await pr.ApplyAsync(new PullRequestEvent { MarksUpdated = marks });

            Assert.False(slice.IsReviewed);
            Assert.True(slice.ChangedSinceMark);
            Assert.Equal("Changed after review", slice.StateLabel);
            Assert.Contains("1 changed since you marked it", pr.Slices.SliceProgressLabel, StringComparison.Ordinal);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task MarkReviewedSaysWhatIsStillOpenAndNeedsASecondPress()
    {
        (PullRequestViewModel pr, FixtureReviewSource source) = await LoadSlicedAsync();
        try
        {
            string path = pr.Slices.CurrentSlice!.Files[1].Path;
            FlagsReady flags = new();
            flags.Flags.Add(new RedFlag { Id = "f1", Kind = FlagKind.GuardRemoved, Path = path, Side = DiffSide.Right, Line = 1, Message = "A null check was removed." });
            await pr.ApplyAsync(new PullRequestEvent { FlagsReady = flags });

            await pr.Slices.MarkSliceReviewedAsync();
            Assert.True(pr.Slices.MarkReviewed.IsArmed);
            Assert.Equal("1 flag", pr.Slices.MarkReviewed.Hint);
            Assert.Equal("Press again to mark reviewed", pr.Slices.MarkReviewed.Label);
            Assert.Empty(source.MarkRequests);

            await pr.Slices.MarkSliceReviewedAsync();
            Assert.Single(source.MarkRequests);
            Assert.False(pr.Slices.MarkReviewed.IsArmed);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task FlagsSitUnderTheirLineAndGStepsThroughThemInReadingOrder()
    {
        (PullRequestViewModel pr, FixtureReviewSource _) = await LoadSlicedAsync();
        try
        {
            string first = pr.Slices.CurrentSlice!.Files[0].Path;
            int line = pr.CurrentDiff!.Rows.First(r => r.Kind == DiffRowKind.Added).NewNumber;
            FlagsReady flags = new();
            flags.Flags.Add(new RedFlag { Id = "f-raw", Kind = FlagKind.RawOutput, Path = first, Side = DiffSide.Right, Line = line, Message = "`@Html.Raw` writes `Model.Notes` without encoding." });
            flags.Flags.Add(new RedFlag { Id = "f-sql", Kind = FlagKind.RawSql, Path = pr.Slices.CurrentSlice.Files[1].Path, Side = DiffSide.Right, Line = 3, Message = "`FromSqlRaw` with an interpolated string." });
            await pr.ApplyAsync(new PullRequestEvent { FlagsReady = flags });

            Assert.Equal(2, pr.Slices.CurrentSlice.FlagCount);
            Assert.NotNull(pr.CurrentDiff!.CardLine("flag:f-raw"));
            Assert.Equal("Raw output", pr.Slices.ResolveFlagCard("flag:f-raw")!.Flag.KindLabel);
            Assert.Contains(pr.Markers, m => m.Id == "f-raw" && m.NewLine == line);

            await pr.Slices.NextFlagAsync();
            Assert.Equal("f-raw", pr.Slices.CurrentFlag!.Id);
            await pr.Slices.NextFlagAsync();
            Assert.Equal("f-sql", pr.Slices.CurrentFlag!.Id);
            Assert.Equal(pr.Slices.CurrentSlice.Files[1].Path, pr.SelectedFile!.Path);
            await pr.Slices.PreviousFlagAsync();
            Assert.Equal("f-raw", pr.Slices.CurrentFlag!.Id);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task MechanicalOnlyListsItsGroupsNotItsFiles()
    {
        PullRequestViewModel pr = await Fixture.LoadAsync(Fixture.CreateRefactorSource());
        try
        {
            TriageGroup group = pr.Triage!.Groups.First(g => pr.Triage.Hunks.Any(h => h.GroupId == g.Id && h.Fold == FoldKind.Mechanical));
            List<string> members = pr.Triage.Hunks.Where(h => h.GroupId == group.Id && h.Fold == FoldKind.Mechanical).Select(h => h.Path).Distinct().ToList();
            SlicesReady ready = new();
            Slice slice = new() { Id = "m", Title = "Mechanical only", Kind = SliceKind.MechanicalOnly };
            slice.Files.AddRange(members.Select((p, i) => new SliceFile { Path = p, Order = i, Why = "every change is proven mechanical" }));
            ready.Slices.Add(slice);
            await pr.ApplyAsync(new PullRequestEvent { SlicesReady = ready });
            await pr.Slices.SelectSliceAsync(pr.Slices.All.Single());

            Assert.True(pr.Slices.IsMechanicalSlice);
            Assert.Contains($"{group.Title} · {group.MemberCount} site{(group.MemberCount == 1 ? "" : "s")}", pr.Slices.MechanicalGroups);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task AFlagCardMarkedNewRendersWithoutWritingItsLabelBack()
    {
        // Run.Text binds two-way by default; with a StringFormat it once wrote "  · New" back into the label, forever.
        PullRequestViewModel pr = await Fixture.LoadAsync(Fixture.CreateSource());
        Window window = new();
        try
        {
            FlagViewModel flag = new(new RedFlag { Id = "f1", Kind = FlagKind.RawOutput, Path = "a.cs", Line = 1, Message = "`@Html.Raw(` writes without encoding." }) { ChangeLabel = "New" };
            window.Content = new Views.FlagCardView { DataContext = new FlagCardContext(pr, flag) };
            window.Show();
            window.UpdateLayout();

            Assert.Equal("New", flag.ChangeLabel);
            IEnumerable<string?> text = window.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().First().Inlines!.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text);
            Assert.Equal("Flag  Raw output  · New", string.Concat(text));
        }
        finally
        {
            window.Close();
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task WhenSlicingFallsBackTheFileListStaysAndSaysWhy()
    {
        PullRequestViewModel pr = await Fixture.LoadAsync(Fixture.CreateSource());
        try
        {
            await pr.ApplyAsync(new PullRequestEvent { SlicesReady = new SlicesReady { FellBack = true, FallbackReason = "No changed page, controller or endpoint: showing the file list." } });

            Assert.False(pr.Slices.HasSlices);
            Assert.True(pr.ShowsFileTree);
            Assert.Equal("No changed page, controller or endpoint: showing the file list.", pr.Slices.SliceFallbackReason);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task MarkReviewedCountsBoilerplateFoldsNobodyOpenedUntilTheyAreOpened()
    {
        FixtureReviewSource source = Fixture.CreateRefactorSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        try
        {
            // Make one folded hunk a boilerplate fold: summarised, not proven, so somebody should open it.
            TriageReady triage = pr.Triage!.Clone();
            HunkTriage hunk = triage.Hunks.First(DiffFolds.Folds);
            hunk.Fold = FoldKind.Boilerplate;
            await pr.ApplyAsync(new PullRequestEvent { TriageReady = triage });
            SlicesReady ready = new();
            Slice slice = new() { Id = "s", Title = "Audit", Kind = SliceKind.Feature, SeedPath = hunk.Path };
            slice.Files.Add(new SliceFile { Path = hunk.Path, Order = 1, Why = "entry point" });
            ready.Slices.Add(slice);
            ready.Units.Add(new UnitFingerprint { Unit = hunk.Path, Path = hunk.Path, Fingerprint = "fp", OpenLines = 3 });
            await pr.ApplyAsync(new PullRequestEvent { SlicesReady = ready });
            await Fixture.WaitUntilAsync(() => pr.SelectedFile?.Path == hunk.Path && pr.CurrentDiff is not null);

            await pr.Slices.MarkSliceReviewedAsync();
            Assert.True(pr.Slices.MarkReviewed.IsArmed);
            Assert.Equal("1 fold not opened", pr.Slices.MarkReviewed.Hint);
            Assert.Empty(source.MarkRequests);

            // Opening the slice's folds clears the hint: the next press marks at once.
            pr.Slices.MarkReviewed.IsArmed = false;
            pr.OpenSliceFolds();
            await pr.Slices.MarkSliceReviewedAsync();
            Assert.False(pr.Slices.MarkReviewed.IsArmed);
            Assert.Equal([hunk.Path], Assert.Single(source.MarkRequests).Units);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task OpenAllFoldsInTheSliceOpensEveryFoldInItsFiles()
    {
        PullRequestViewModel pr = await Fixture.LoadAsync(Fixture.CreateRefactorSource());
        try
        {
            IGrouping<string, HunkTriage> folded = pr.Triage!.Hunks.Where(DiffFolds.Folds).GroupBy(h => h.Path).First();
            SlicesReady ready = new();
            Slice slice = new() { Id = "s", Title = "Audit", Kind = SliceKind.Feature, SeedPath = folded.Key };
            slice.Files.Add(new SliceFile { Path = folded.Key, Order = 1, Why = "entry point" });
            ready.Slices.Add(slice);
            await pr.ApplyAsync(new PullRequestEvent { SlicesReady = ready });
            await Fixture.WaitUntilAsync(() => pr.SelectedFile?.Path == folded.Key && pr.CurrentDiff is not null);

            pr.OpenSliceFolds();

            Assert.All(folded, h => Assert.True(pr.IsFoldOpened(DiffFolds.IdFor(h))));
            Assert.All(folded, h => Assert.True(pr.ResolveFold(DiffFold.CardPrefix + DiffFolds.IdFor(h))!.IsExpanded));
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task WhileSlicingRunsTheFileListSaysSoAndCountsUpUntilTheSlicesArrive()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        Window window = new() { Content = new Views.PullRequestView { DataContext = pr }, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            Assert.False(pr.Slices.IsSlicing);
            source.Publish(new PullRequestEvent { Progress = new AnalysisProgress { Stage = "slices", Message = "Building feature slices: linking files…" } });
            await Fixture.WaitUntilAsync(() => pr.Slices.IsSlicing);
            Assert.True(pr.ShowsFileTree);
            Assert.Equal("Building feature slices: linking files…", pr.Slices.SlicingStatus);
            // Just started, but the clock keeps ticking on a busy machine.
            Assert.Matches("^0:[0-5][0-9]$", pr.Slices.SlicingElapsedLabel);
            Border banner = window.GetVisualDescendants().OfType<Avalonia.Controls.Border>().Single(b => b.Name == "SlicingBanner");
            Assert.True(banner.IsEffectivelyVisible);

            // Another kind of progress leaves it alone; the next step updates the text, not the clock.
            source.Publish(new PullRequestEvent { Progress = new AnalysisProgress { Stage = "slices", Message = "Building feature slices: grouping changes…" } });
            await Fixture.WaitUntilAsync(() => pr.Slices.SlicingStatus.EndsWith("grouping changes…", StringComparison.Ordinal));
            Assert.True(pr.Slices.IsSlicing);

            source.Publish(new PullRequestEvent { SlicesReady = Slices(pr) });
            await Fixture.WaitUntilAsync(() => pr.Slices.HasSlices);
            Assert.False(pr.Slices.IsSlicing);
            Assert.False(banner.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            await pr.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(59, "0:59")]
    [InlineData(61, "1:01")]
    [InlineData(725, "12:05")]
    public void SlicingTimeReadsAsMinutesAndSeconds(int seconds, string label) =>
        Assert.Equal(label, SlicesViewModel.FormatElapsed(TimeSpan.FromSeconds(seconds)));

    [AvaloniaFact]
    public async Task TheOpenSliceIsCurrentWhileOneOfItsFilesIsTheSelection()
    {
        (PullRequestViewModel pr, FixtureReviewSource _) = await LoadSlicedAsync();
        try
        {
            SliceViewModel slice = pr.Slices.CurrentSlice!;
            Assert.True(slice.IsExpanded);
            Assert.True(slice.IsParentOfSelection);
            Assert.False(slice.IsSelectedRow);
            Assert.Single(slice.Files, f => f.IsCurrent);

            // Folded away, the slice row itself is the selection again.
            slice.IsExpanded = false;
            Assert.True(slice.IsSelectedRow);
            Assert.False(slice.IsParentOfSelection);

            // The row writes no state while the slice is unreviewed, and a short one once it is reviewed.
            Assert.False(slice.ShowsState);
            await pr.Slices.MarkSliceReviewedAsync();
            Assert.True(slice.ShowsState);
            Assert.Equal("✓ Reviewed", slice.ShortStateLabel);
            Assert.Equal(slice.OpenLines.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), slice.ToReadLabel);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }
}
