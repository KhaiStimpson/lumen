using Avalonia.Headless.XUnit;
using Lumen.App.Diff;
using Lumen.App.ViewModels;
using Lumen.Contracts;

#pragma warning disable CA2000 // Test sources hold only in-memory fixture data (their DisposeAsync is a no-op) and the window and view models live for one test.

namespace Lumen.App.Tests;

/// <summary>Mechanical hunks collapse behind a badge in the diff; group members link to each other.</summary>
public sealed class DiffFoldTests
{
    private const string RenamedOnly = "src/Shop.Web/Mapping/ShopMappingProfile.cs";

    [AvaloniaFact]
    public async Task ProvenMechanicalHunksCollapseBehindTheirReasonAndExpand()
    {
        PullRequestViewModel pr = await Fixture.LoadAsync(Fixture.CreateRefactorSource());
        try
        {
            await pr.SelectFileAsync(pr.Files.Single(f => f.Path == RenamedOnly));

            DiffRow badge = Assert.Single(pr.CurrentDiff!.Rows, r => r.CardId?.StartsWith(DiffFold.CardPrefix, StringComparison.Ordinal) == true);
            Assert.Equal(0, pr.CurrentDiff.Additions);
            FoldBadgeViewModel fold = pr.ResolveFold(badge.CardId!)!;
            Assert.StartsWith("pure rename `InvoiceExportRow`→`InvoiceRow`", fold.Reason, StringComparison.Ordinal);
            Assert.Equal(("2 lines", false, "Open"), (fold.LinesLabel, fold.IsExpanded, fold.ToggleLabel));
            Assert.Equal(("Mechanical · Proven", true, false), (fold.KindLabel, fold.IsMechanical, fold.IsBoilerplate));
            Assert.False(pr.IsFoldOpened(fold.Id));

            fold.ToggleCommand.Execute(null);

            // An opened fold shows every line.
            Assert.True(pr.CurrentDiff!.Additions > 0);
            Assert.True(pr.ResolveFold(badge.CardId!)!.IsExpanded);
            Assert.True(pr.IsFoldOpened(fold.Id));
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task BehaviourChangesAreNeverFolded()
    {
        PullRequestViewModel pr = await Fixture.LoadAsync(Fixture.CreateRefactorSource());
        try
        {
            await pr.SelectFileAsync(pr.Files.Single(f => f.Path.EndsWith("Pages/Invoices/Export.cshtml", StringComparison.Ordinal)));

            Assert.DoesNotContain(pr.CurrentDiff!.Rows, r => r.CardId?.StartsWith(DiffFold.CardPrefix, StringComparison.Ordinal) == true);
            Assert.True(pr.CurrentDiff.Additions > 0);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task GroupMembersLinkToEachOtherAcrossFiles()
    {
        PullRequestViewModel pr = await Fixture.LoadAsync(Fixture.CreateRefactorSource());
        try
        {
            TriageGroup group = pr.Triage!.Groups.Single(g => g.Title == "Renamed `InvoiceExportRow`→`InvoiceRow`");
            List<HunkTriage> members = pr.Triage.Hunks.Where(h => h.GroupId == group.Id).ToList();
            await pr.SelectFileAsync(pr.Files.Single(f => f.Path == members[0].Path));
            string first = pr.SelectedFile!.Path;
            DiffRow badge = pr.CurrentDiff!.Rows.First(r => r.CardId?.StartsWith(DiffFold.CardPrefix, StringComparison.Ordinal) == true);
            FoldBadgeViewModel fold = pr.ResolveFold(badge.CardId!)!;
            Assert.True(fold.HasGroup);
            Assert.StartsWith("1 of ", fold.GroupLabel, StringComparison.Ordinal);
            Assert.False(fold.HasPrevious);

            await fold.NextCommand.ExecuteAsync(null);

            Assert.Equal(members[1].Path, pr.SelectedFile!.Path);
            Assert.NotNull(pr.FocusRange);
            Assert.True(first != pr.SelectedFile.Path || members[0].NewStart != members[1].NewStart);
        }
        finally
        {
            await pr.DisposeAsync();
        }
    }
}
