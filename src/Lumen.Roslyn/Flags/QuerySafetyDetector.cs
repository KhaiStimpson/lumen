using Lumen.Domain;
using Microsoft.CodeAnalysis;

namespace Lumen.Roslyn.Flags;

/// <summary>Query safety: <c>IgnoreQueryFilters()</c> added. Test code never serves a request, so it is not read.</summary>
public sealed class QuerySafetyDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context) =>
        file.IsCSharp && !TestPaths.IsTest(file.Path)
            ? file.AddedCode.Where(l => l.Text.Contains("IgnoreQueryFilters(", StringComparison.Ordinal))
                .Select(l => new RedFlag(FlagKind.QuerySafety, file.Path, DiffSide.Right, l.NewNumber!.Value, "`IgnoreQueryFilters()` turns off the global query filters (soft delete, tenant) for this query."))
            : [];
}
