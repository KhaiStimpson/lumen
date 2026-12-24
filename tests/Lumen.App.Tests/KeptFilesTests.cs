using Avalonia.Headless.XUnit;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>What a review keeps of the files read: enough to go back to, not every file of a big change.</summary>
public sealed class KeptFilesTests
{
    [AvaloniaFact]
    public async Task AFileReadLongAgoIsAskedForAgainAndShowsTheSame()
    {
        FixtureReviewSource fixture = Fixture.CreateSource();
        (IReviewSource source, HeldReviewSource control) = HeldReviewSource.Around(fixture);
        control.Change = (_, reply) => reply is FileDiff diff ? WithLongTail(diff) : reply;
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        try
        {
            List<FileEntryViewModel> files = [.. pr.Files.Where(f => f.Model.Additions > 0).Take(4)];
            foreach (FileEntryViewModel file in files)
            {
                await pr.SelectFileAsync(file);
            }

            string first = await TextOfAsync(pr, files[0]);
            fixture.DiffRequests.Clear();

            // The last one is still here; the first makes room for three others and has to come back.
            await TextOfAsync(pr, files[0]);
            Assert.Empty(fixture.DiffRequests);
            foreach (FileEntryViewModel file in files.Skip(1))
            {
                await pr.SelectFileAsync(file);
            }

            Assert.Equal(first, await TextOfAsync(pr, files[0]));
            Assert.Equal(files[0].Path, Assert.Single(fixture.DiffRequests, r => r.Path == files[0].Path).Path);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task AFileWithACommentBeingWrittenKeepsItsLines()
    {
        FixtureReviewSource fixture = Fixture.CreateSource();
        (IReviewSource source, HeldReviewSource control) = HeldReviewSource.Around(fixture);
        control.Change = (_, reply) => reply is FileDiff diff ? WithLongTail(diff) : reply;
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        try
        {
            FileEntryViewModel commented = pr.Files.First(f => f.Model.Additions > 0 && pr.Threads.All(t => t.Path != f.Path));
            await pr.SelectFileAsync(commented);
            DiffRow row = pr.CurrentDiff!.Rows.First(r => r.Kind == DiffRowKind.Added);
            Assert.NotNull(pr.StartLineComment(LineSide.Right, row.NewNumber));
            string? line = pr.LinesText(commented.Path, row.NewNumber, row.NewNumber);
            Assert.NotNull(line);

            foreach (FileEntryViewModel other in pr.Files.Where(f => f != commented && f.Model.Additions > 0).Take(4).ToList())
            {
                await pr.SelectFileAsync(other);
            }

            Assert.Equal(line, pr.LinesText(commented.Path, row.NewNumber, row.NewNumber));
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task SymbolsOfAFileReadLongAgoComeBackWithTheFile()
    {
        int asked = 0;
        (IReviewSource source, HeldReviewSource control) = HeldReviewSource.Around(Fixture.CreateSource());
        control.Change = (method, reply) =>
        {
            if (reply is not FileSymbols symbols || method != nameof(IReviewSource.GetFileSymbolsAsync))
            {
                return reply;
            }

            asked++;
            FileSymbols many = new() { Path = symbols.Path, Side = symbols.Side, Status = SymbolStatus.Ready };
            many.Classifications.AddRange(Enumerable.Range(1, 60_000).Select(line => new ClassifiedSpan { Line = line, Length = 1, Classification = "keyword" }));
            return many;
        };
        PullRequestViewModel pr = await Fixture.LoadAsync(source);
        try
        {
            List<FileEntryViewModel> files = [.. pr.Files.Take(3)];
            foreach (FileEntryViewModel file in files)
            {
                await ShowWithSymbolsAsync(pr, file);
            }

            int before = asked;
            await ShowWithSymbolsAsync(pr, files[2]);
            Assert.Equal(before, asked);

            await ShowWithSymbolsAsync(pr, files[0]);
            Assert.Equal(before + 2, asked);
            Assert.NotEmpty(pr.CurrentSymbols.ClassificationsOn(LineSide.Right, 1));
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task OnlyTheEditorOnScreenHoldsTheDiffAndTogglingKeepsThePlace()
    {
        await using AppSession session = await AppSession.OpenAsync();
        PullRequestViewModel pr = session.PullRequest;
        DiffEditor unified = session.Find<DiffEditor>("Editor");
        SplitDiffView split = session.Find<SplitDiffView>("SplitEditor");
        Assert.Same(pr.CurrentDiff, unified.Diff);
        Assert.Null(split.Diff);

        unified.ScrollTo(120);
        await Fixture.PumpAsync();
        double place = unified.VerticalOffset;
        Assert.True(place > 0);
        pr.ToggleSplitView();
        await Fixture.PumpAsync();
        Assert.Same(pr.CurrentDiff, split.Diff);
        pr.ToggleSplitView();
        await Fixture.PumpAsync();
        Assert.Equal(place, unified.VerticalOffset);

        // Another file: the hidden editor lets the old one go, and shows the new one when it is asked for.
        pr.ToggleSplitView();
        await pr.SelectFileAsync(pr.Files.First(f => f.Path != pr.SelectedFile!.Path && f.Model.Additions > 0));
        await Fixture.PumpAsync();
        Assert.Same(pr.CurrentDiff, split.Diff);
        Assert.Null(unified.Diff);
        pr.ToggleSplitView();
        await Fixture.PumpAsync();
        Assert.Same(pr.CurrentDiff, unified.Diff);
    }

    private static async Task<string> TextOfAsync(PullRequestViewModel pr, FileEntryViewModel file)
    {
        await pr.SelectFileAsync(file);
        Assert.Equal(file.Path, pr.CurrentDiff!.Path);
        return pr.CurrentDiff.Text;
    }

    private static async Task ShowWithSymbolsAsync(PullRequestViewModel pr, FileEntryViewModel file)
    {
        await pr.SelectFileAsync(file);
        await Fixture.WaitUntilAsync(() => pr.CurrentSymbols.Path == file.Path && pr.CurrentSymbols.IsReady(LineSide.Left));
    }

    /// <summary>The recorded diff with 40,000 more lines, so a few files are more than a review keeps.</summary>
    private static FileDiff WithLongTail(FileDiff diff)
    {
        FileDiff longer = diff.Clone();
        DiffHunk tail = new() { OldStart = 100_000, NewStart = 100_000, Header = "@@ -100000 +100000 @@" };
        tail.Lines.AddRange(Enumerable.Range(100_000, 40_000).Select(n => new DiffLine { Kind = DiffLineKind.Context, OldNumber = n, NewNumber = n, Text = "tail" }));
        longer.Hunks.Add(tail);
        return longer;
    }
}
