using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>A label that expects real behaviour, overlapping a hunk triage folded. The worst bug folding can ship. The worst bug triage can ship.</summary>
public sealed record MechanicalFalsePositive(TriageLabel Label, HunkTriage Hunk);
