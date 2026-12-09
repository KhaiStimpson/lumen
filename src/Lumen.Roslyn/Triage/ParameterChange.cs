using Microsoft.CodeAnalysis;

namespace Lumen.Roslyn.Triage;

internal sealed record ParameterChange(string Name, bool IsConstructor, ParameterChangeKind Kind, int Index, string Parameter, string? NewName)
{
    public string Description => Kind switch
    {
        ParameterChangeKind.Added => $"added parameter `{Parameter}`",
        ParameterChangeKind.Removed => $"removed parameter `{Parameter}`",
        _ => $"renamed parameter `{Parameter}`→`{NewName}`",
    };

    /// <summary>True when a call's arguments changed exactly as this signature change requires.</summary>
    public bool Applies(List<string> before, List<string> after)
    {
        switch (Kind)
        {
            case ParameterChangeKind.Added when after.Count == before.Count + 1:
                return Enumerable.Range(0, after.Count).Any(i =>
                    (i == Index || after[i].StartsWith(Parameter + " :", StringComparison.Ordinal)) &&
                    after.Where((_, j) => j != i).SequenceEqual(before));
            case ParameterChangeKind.Removed when before.Count == after.Count + 1:
                return Enumerable.Range(0, before.Count).Any(i =>
                    (i == Index || before[i].StartsWith(Parameter + " :", StringComparison.Ordinal)) &&
                    before.Where((_, j) => j != i).SequenceEqual(after));
            case ParameterChangeKind.Renamed when before.Count == after.Count:
                List<(string First, string Second)> diffs = before.Zip(after).Where(p => p.First != p.Second).ToList();
                return diffs.Count == 1 &&
                       diffs[0].First.StartsWith(Parameter + " :", StringComparison.Ordinal) &&
                       diffs[0].Second == NewName + diffs[0].First[Parameter.Length..];
            default:
                return false;
        }
    }
}
