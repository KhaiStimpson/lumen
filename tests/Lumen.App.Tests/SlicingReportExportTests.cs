using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Lumen.App.Services;
using Lumen.App.ViewModels;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Exporting the anonymized slicing report: from the palette, shown in full, saved only where the user picks.</summary>
public sealed class SlicingReportExportTests
{
    private sealed class FakeSaver : IReportFileSaver
    {
        public List<(string Name, string Text)> Saved { get; } = [];

        public string? Answer { get; set; } = "report.json";

        public Task<string?> SaveAsync(string suggestedFileName, string text, CancellationToken cancellationToken)
        {
            Saved.Add((suggestedFileName, text));
            return Task.FromResult(Answer);
        }
    }

    [AvaloniaFact]
    public async Task ThePaletteOpensTheReportAndSaveWritesWhatWasShown()
    {
        await using AppSession session = await AppSession.OpenAsync();
        MainWindowViewModel vm = session.ViewModel;
        FakeSaver saver = new FakeSaver();
        vm.ReportSaver = saver;

        vm.Palette.Query = ">anonymized";
        PaletteItemViewModel action = Assert.Single(vm.Palette.Items);
        Assert.Equal("Export anonymized slicing report…", action.Title);
        await vm.Palette.RunCommand.ExecuteAsync(null);
        await Fixture.PumpAsync(5);

        SlicingReportViewModel report = Assert.IsType<Lumen.App.ViewModels.SlicingReportViewModel>(vm.SlicingReport);
        Assert.True(vm.IsSlicingReportOpen);
        Assert.Contains("kelpie-slicing-report/1", report.Text, StringComparison.Ordinal);
        Assert.True(session.Find<TextBox>("ReportText").IsEffectivelyVisible);
        Assert.Equal(report.Text, session.Find<TextBox>("ReportText").Text);
        Assert.Empty(saver.Saved);
        session.Capture("70-slicing-report.png");

        await report.SaveCommand.ExecuteAsync(null);

        (string Name, string Text) saved = Assert.Single(saver.Saved);
        Assert.Equal(("slicing-report-20261207-0900.json", report.Text), saved);
        Assert.Equal("Saved to report.json.", report.Status);

        // Escape closes the card.
        await session.PressAsync(PhysicalKey.Escape);
        Assert.False(vm.IsSlicingReportOpen);
    }

    [AvaloniaFact]
    public async Task AReportThatFailedTheLeakCheckSaysWhereAndCantBeSaved()
    {
        await using AppSession session = await AppSession.OpenAsync();
        MainWindowViewModel vm = session.ViewModel;
        FakeSaver saver = new FakeSaver();
        vm.ReportSaver = saver;
        session.Source.SlicingReport = new SlicingReportReply
        {
            Passed = false,
            LeakField = "$.slices[0].files[0].folder",
            LeakToken = "Invoices",
            LeakProblem = "contains a folder name from the repository",
        };

        await vm.ExportSlicingReportAsync();
        await Fixture.PumpAsync(5);

        SlicingReportViewModel report = vm.SlicingReport!;
        Assert.False(report.HasText);
        Assert.Contains("$.slices[0].files[0].folder", report.Problem, StringComparison.Ordinal);
        Assert.Contains("Nothing was written", report.Problem, StringComparison.Ordinal);
        Assert.False(report.SaveCommand.CanExecute(null));
        Assert.True(session.Find<TextBlock>("ReportProblem").IsEffectivelyVisible);
        Assert.Empty(saver.Saved);

        report.CloseCommand.Execute(null);
        Assert.Null(vm.SlicingReport);
    }
}
