namespace Lumen.Analysis;

/// <summary>
/// One human judgement about a span of a pull request: "this is where a reviewer should (not) look".
/// Lines are 1-based and inclusive, on the head side unless <see cref="Side"/> is "old" (pure deletions have no head lines).
/// </summary>
public sealed record TriageLabel
{
    public required string Path { get; init; }

    public required int StartLine { get; init; }

    public required int EndLine { get; init; }

    public required LabelTier Tier { get; init; }

    public string Note { get; init; } = "";

    /// <summary>"head" (default) or "old".</summary>
    public string Side { get; init; } = "head";

    /// <summary>True until a human has confirmed the label.</summary>
    public bool Draft { get; init; }
}
