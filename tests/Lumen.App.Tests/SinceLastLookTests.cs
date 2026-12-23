using Avalonia.Headless.XUnit;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>"Since my last look" shows every file the engine lists, with or without lines to read.</summary>
public sealed class SinceLastLookTests
{
    private const string Undone = "src/Undone.cs";

    private static async Task<PullRequestViewModel> OpenAsync()
    {
        FixtureReviewSource source = Fixture.CreateSource();
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        source.Publish(new PullRequestEvent { SlicesReady = SliceTests.Slices(pr) });
        await Fixture.WaitUntilAsync(() => pr.Slices.HasSlices && pr.SelectedFile is not null);
        return pr;
    }

    private static SinceLastLook Since(params FileDiff[] files)
    {
        SinceLastLook since = new() { OldHeadSha = new string('a', 40), NewHeadSha = new string('b', 40) };
        since.Files.AddRange(files);
        return since;
    }

    private static SinceLastLook SinceUndone()
    {
        DiffHunk hunk = new() { OldStart = 1, OldCount = 1, Header = "@@ -1,1 +0,0 @@" };
        hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.Removed, Text = "class Undone;", OldNumber = 1 });
        FileDiff file = new() { Path = Undone };
        file.Hunks.Add(hunk);
        SinceLastLook since = Since(file);
        since.Undone.Add(new ChangedFileSummary { Path = Undone, Kind = FileChangeKind.Deleted, Deletions = 1 });
        return since;
    }

    [AvaloniaFact]
    public async Task ASliceWhoseFileChangedWithoutLinesToReadIsShown()
    {
        PullRequestViewModel pr = await OpenAsync();
        SliceViewModel changed = pr.Slices.All.First(s => !s.IsMechanicalOnly);

        // What the engine sends for a new version of a binary file, or a rename.
        pr.Slices.ApplySinceLastLook(Since(new FileDiff { Path = changed.Files[0].Path }));

        Assert.Contains(changed, pr.Slices.SliceGroups.SelectMany(g => g.Slices));
        Assert.DoesNotContain("0 slices changed", pr.Slices.SinceLookSummary, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task ASliceOpensOnAFileThatChangedSinceTheLastLook()
    {
        PullRequestViewModel pr = await OpenAsync();
        SliceViewModel slice = pr.Slices.All.First(s => s.Files.Count(f => f.File is not null) > 1);
        string changed = slice.Files.Last(f => f.File is not null).Path;
        pr.Slices.ApplySinceLastLook(Since(new FileDiff { Path = changed }, SinceUndone().Files[0]));
        await pr.SelectFileAsync(pr.Files.First(f => slice.Files.All(own => own.Path != f.Path)));

        await pr.Slices.SelectSliceAsync(slice);

        Assert.Equal(changed, pr.SelectedFile?.Path);
    }

    [AvaloniaFact]
    public async Task AFileUndoneSinceTheLastLookIsListedAndOpens()
    {
        PullRequestViewModel pr = await OpenAsync();

        pr.Slices.ApplySinceLastLook(SinceUndone());
        await Fixture.WaitUntilAsync(() => pr.SelectedFile?.Path == Undone && pr.CurrentDiff is not null);

        SliceGroupViewModel group = Assert.Single(pr.Slices.SliceGroups);
        Assert.Equal("No longer in this change", group.Title);
        Assert.Equal([Undone], Assert.Single(group.Slices).Files.Select(f => f.Path));
        Assert.Equal([Undone], pr.ScopeFiles.Select(f => f.Path));
        Assert.Contains("1 file no longer in this change", pr.Slices.SinceLookSummary, StringComparison.Ordinal);
        Assert.DoesNotContain(pr.Slices.All, s => s.Files.Any(f => f.Path == Undone));

        await pr.Slices.MarkSliceReviewedAsync();
        Assert.Contains("nothing to mark", pr.Toast, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task RegroupingTheTestsKeepsThePlaceOnAnUndoneFile()
    {
        PullRequestViewModel pr = await OpenAsync();
        pr.Slices.ShowSinceLastLook = true;
        SinceLastLook since = SinceUndone();
        since.Files.Add(new FileDiff { Path = pr.Slices.All.First(s => s.IsShared).Files[0].Path });
        pr.Slices.ApplySinceLastLook(since);
        await pr.Slices.SelectSliceAsync(pr.Slices.SliceGroups[^1].Slices[0]);

        pr.Slices.TestsInOneSlice = !pr.Slices.TestsInOneSlice;

        Assert.Equal(Undone, Assert.Single(pr.Slices.CurrentSlice!.Files).Path);
        Assert.Equal(Undone, pr.SelectedFile?.Path);
    }

    [AvaloniaFact]
    public async Task LeavingSinceMyLastLookGoesBackToTheChangesOwnSlices()
    {
        PullRequestViewModel pr = await OpenAsync();
        pr.Slices.ShowSinceLastLook = true;
        pr.Slices.ApplySinceLastLook(SinceUndone());
        await Fixture.WaitUntilAsync(() => pr.SelectedFile?.Path == Undone);

        pr.Slices.ShowSinceLastLook = false;
        await Fixture.WaitUntilAsync(() => pr.SelectedFile is { } file && file.Path != Undone);

        Assert.DoesNotContain(pr.Slices.SliceGroups, g => g.Title == "No longer in this change");
        Assert.Contains(pr.Slices.CurrentSlice, pr.Slices.All);
    }
}
