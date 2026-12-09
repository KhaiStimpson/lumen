using Lumen.Analysis.Tests.Support;
using Lumen.Domain;

namespace Lumen.Analysis.Tests;

public class TriageEvaluationTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "fixtures", "triage", "acme-shop-1");

    /// <summary>Stands in for the Phase 2 classifiers: calls Fmt.cs and Sneaky.cs formatting-only. Sneaky.cs is a lie.</summary>
    private sealed class ClaimsFormatting : IHunkClassifier
    {
        public HunkVerdict? Classify(HunkContext context) =>
            context.File.Path is "src/Fmt.cs" or "src/Sneaky.cs"
                ? new(ChangeClass.Formatting, FoldKind.Mechanical, ["formatting only"])
                : null;
    }

    private static (TriageLabelSet Labels, TriageResult Triage) Load()
    {
        TriageLabelSet labels = TriageLabelSet.Load(Path.Combine(FixtureDir, "labels.json"));
        IReadOnlyList<ChangedFile> files = ChangedFiles.FromUnifiedDiff(File.ReadAllText(Path.Combine(FixtureDir, "diff.patch")));
        TriageResult triage = new TriagePipeline([new ClaimsFormatting()]).Run(TestDiffs.Snapshot(files));
        return (labels, triage);
    }

    [Fact]
    public void LabelsLoadFromTheFixtureFormat()
    {
        IReadOnlyList<TriageLabel> labels = TriageLabelSet.Load(Path.Combine(FixtureDir, "labels.json")).Labels;

        Assert.Equal(5, labels.Count);
        TriageLabel guard = labels[0];
        Assert.Equal(("src/Order.cs", "old", 13, LabelTier.Critical, "removed null guard"), (guard.Path, guard.Side, guard.StartLine, guard.Tier, guard.Note));
        Assert.True(labels.Single(l => l.Path == "src/Fresh.cs").Draft);
        Assert.False(guard.Draft);
        Assert.Equal("head", labels[1].Side);
    }

    [Fact]
    public void LabelSetRoundTripsThroughJson()
    {
        TriageLabelSet set = TriageLabelSet.Load(Path.Combine(FixtureDir, "labels.json"));

        TriageLabelSet back = TriageLabelSet.Parse(set.ToJson());

        Assert.Equal(set.Labels, back.Labels);
    }

    [Fact]
    public void ReportsCriticalRecall()
    {
        (TriageLabelSet labels, TriageResult triage) = Load();

        TriageEvaluationReport report = TriageEvaluation.Evaluate(labels, triage);

        Assert.Equal(3, report.CriticalLabels);
        Assert.Equal(1, report.CriticalRecalled);
        Assert.Equal(1.0 / 3, report.CriticalRecall, 3);
        Assert.Equal(["src/Sneaky.cs", "src/Gone.cs"], report.MissedCritical.Select(l => l.Path));
    }

    [Fact]
    public void FlagsRealChangesCalledMechanical()
    {
        (TriageLabelSet labels, TriageResult triage) = Load();

        TriageEvaluationReport report = TriageEvaluation.Evaluate(labels, triage);

        MechanicalFalsePositive fp = Assert.Single(report.MechanicalFalsePositives);
        Assert.Equal("src/Sneaky.cs", fp.Label.Path);
        Assert.Equal(ChangeClass.Formatting, fp.Hunk.Class);
    }

    [Fact]
    public void CorrectlySkippedFormattingIsNotAFalsePositive()
    {
        (TriageLabelSet labels, TriageResult triage) = Load();

        TriageEvaluationReport report = TriageEvaluation.Evaluate(labels, triage);

        Assert.DoesNotContain(report.MechanicalFalsePositives, f => f.Label.Path == "src/Fmt.cs");
    }

    [Fact]
    public void ReportsLabelsThatMatchNoHunk()
    {
        (TriageLabelSet labels, TriageResult triage) = Load();

        TriageEvaluationReport report = TriageEvaluation.Evaluate(labels, triage);

        Assert.Equal("src/Gone.cs", Assert.Single(report.UnmatchedLabels).Path);
    }

    [Fact]
    public void CountsChangedLinesPerFoldAndClass()
    {
        (TriageLabelSet labels, TriageResult triage) = Load();

        TriageEvaluationReport report = TriageEvaluation.Evaluate(labels, triage);

        Assert.Equal(4, report.LinesPerFold[FoldKind.Open]);
        Assert.Equal(4, report.LinesPerFold[FoldKind.Mechanical]);
        Assert.False(report.LinesPerFold.ContainsKey(FoldKind.Boilerplate));
        Assert.Equal(4, report.LinesPerClass[ChangeClass.Formatting]);
        Assert.Equal(8, report.TotalLines);
        Assert.Equal(1, report.DraftLabels);
    }

    [Fact]
    public void DescribeNamesTheFindingsInWords()
    {
        (TriageLabelSet labels, TriageResult triage) = Load();

        string text = TriageEvaluation.Evaluate(labels, triage).Describe();

        Assert.Contains("Critical recall: 1/3", text, StringComparison.Ordinal);
        Assert.Contains("Mechanical false positives: 1", text, StringComparison.Ordinal);
        Assert.Contains("src/Sneaky.cs:8-8", text, StringComparison.Ordinal);
        Assert.Contains("Draft labels", text, StringComparison.Ordinal);
    }

    [Fact]
    public void NoCriticalLabelsMeansFullRecall()
    {
        TriageEvaluationReport report = TriageEvaluation.Evaluate(new TriageLabelSet([]), TriageResult.Empty);

        Assert.Equal(1.0, report.CriticalRecall);
        Assert.Empty(report.MechanicalFalsePositives);
    }
}
