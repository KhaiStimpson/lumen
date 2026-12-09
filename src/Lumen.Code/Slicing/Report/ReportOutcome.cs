namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportOutcome
{
    public bool FellBack { get; init; }

    /// <summary>NoEntryPoint, OverBudget, Failed or Other; empty when slicing did not fall back.</summary>
    public string FallbackClass { get; init; } = "";

    /// <summary>The step slicing stopped in (Index, Links, Slicing), when it stopped.</summary>
    public string StoppedIn { get; init; } = "";
}
