using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>Scores a triage against human labels: did critical hunks surface, and was anything real called mechanical?</summary>
public static class TriageEvaluation
{
    public static TriageEvaluationReport Evaluate(TriageLabelSet labels, TriageResult triage)
    {
        List<TriageLabel> missed = new();
        List<MechanicalFalsePositive> falsePositives = new();
        List<TriageLabel> unmatched = new();
        int critical = 0;

        foreach (TriageLabel label in labels.Labels)
        {
            List<HunkTriage> overlapping = triage.Hunks.Where(h => Overlaps(label, h)).ToList();
            if (overlapping.Count == 0)
            {
                unmatched.Add(label);
            }

            if (label.Tier == LabelTier.Critical)
            {
                critical++;
                if (!overlapping.Any(h => h.Fold == FoldKind.Open))
                {
                    missed.Add(label);
                }
            }

            if (label.Tier is LabelTier.Critical or LabelTier.WorthALook)
            {
                falsePositives.AddRange(overlapping
                    .Where(h => h.Fold != FoldKind.Open)
                    .Select(h => new MechanicalFalsePositive(label, h)));
            }
        }

        return new TriageEvaluationReport(
            critical,
            missed,
            falsePositives,
            unmatched,
            SumBy(triage.Hunks, h => h.Fold),
            SumBy(triage.Hunks, h => h.Class),
            labels.Labels.Count(l => l.Draft));
    }

    private static Dictionary<TKey, int> SumBy<TKey>(IEnumerable<HunkTriage> hunks, Func<HunkTriage, TKey> key)
        where TKey : notnull =>
        hunks.GroupBy(key).ToDictionary(g => g.Key, g => g.Sum(h => h.ChangedLines));

    private static bool Overlaps(TriageLabel label, HunkTriage hunk)
    {
        if (!string.Equals(label.Path, hunk.Path, StringComparison.Ordinal))
        {
            return false;
        }

        (int? start, int? end) = string.Equals(label.Side, "old", StringComparison.OrdinalIgnoreCase)
            ? (hunk.OldStart, hunk.OldEnd)
            : (hunk.NewStart, hunk.NewEnd);

        return start is { } s && end is { } e && label.StartLine <= e && label.EndLine >= s;
    }
}
