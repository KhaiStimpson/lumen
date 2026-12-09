using System.Text;
using Lumen.Domain;

namespace Lumen.Analysis;

public sealed record TriageEvaluationReport(
    int CriticalLabels,
    IReadOnlyList<TriageLabel> MissedCritical,
    IReadOnlyList<MechanicalFalsePositive> MechanicalFalsePositives,
    IReadOnlyList<TriageLabel> UnmatchedLabels,
    IReadOnlyDictionary<FoldKind, int> LinesPerFold,
    IReadOnlyDictionary<ChangeClass, int> LinesPerClass,
    int DraftLabels)
{
    public int CriticalRecalled => CriticalLabels - MissedCritical.Count;

    /// <summary>Share of Critical labels left open (not folded); 1 when there are none.</summary>
    public double CriticalRecall => CriticalLabels == 0 ? 1 : (double)CriticalRecalled / CriticalLabels;

    public int TotalLines => LinesPerFold.Values.Sum();

    public string Describe()
    {
        StringBuilder sb = new();
        sb.Append("Critical recall: ").Append(CriticalRecalled).Append('/').Append(CriticalLabels)
            .Append(" (").Append(CriticalRecall.ToString("P0", System.Globalization.CultureInfo.InvariantCulture)).AppendLine(")");
        foreach (TriageLabel miss in MissedCritical)
        {
            sb.Append("  missed: ").Append(Where(miss)).Append(' ').AppendLine(miss.Note);
        }

        sb.Append("Mechanical false positives: ").Append(MechanicalFalsePositives.Count).AppendLine();
        foreach (MechanicalFalsePositive fp in MechanicalFalsePositives)
        {
            sb.Append("  ").Append(Where(fp.Label)).Append(" labelled ").Append(fp.Label.Tier)
                .Append(" but triaged ").Append(fp.Hunk.Class).Append('/').Append(fp.Hunk.Fold).AppendLine();
        }

        if (UnmatchedLabels.Count > 0)
        {
            sb.Append("Labels matching no hunk: ").AppendLine(string.Join(", ", UnmatchedLabels.Select(Where)));
        }

        if (DraftLabels > 0)
        {
            sb.Append("Draft labels (not yet confirmed by a human): ").Append(DraftLabels).AppendLine();
        }

        sb.Append("Lines per fold (").Append(TotalLines).AppendLine(" changed):");
        foreach (FoldKind tier in Enum.GetValues<FoldKind>())
        {
            sb.Append("  ").Append(tier).Append(": ").AppendLine(LinesPerFold.GetValueOrDefault(tier).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        sb.AppendLine("Lines per class:");
        foreach ((ChangeClass cls, int lines) in LinesPerClass.OrderByDescending(kv => kv.Value))
        {
            sb.Append("  ").Append(cls).Append(": ").AppendLine(lines.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static string Where(TriageLabel l) => $"{l.Path}:{l.StartLine}-{l.EndLine}{(l.Side == "old" ? " (old)" : "")}";
}
