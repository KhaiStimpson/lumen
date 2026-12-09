using System.Text.RegularExpressions;
using Lumen.Domain;
using Microsoft.CodeAnalysis;
using static Lumen.Roslyn.Flags.RedFlags;

namespace Lumen.Roslyn.Flags;

/// <summary>Raw SQL: <c>FromSqlRaw</c>/<c>ExecuteSqlRaw</c>/<c>SqlQueryRaw</c> given an interpolated or concatenated string, outside tests.</summary>
public sealed partial class RawSqlDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        // Test code never serves a request.
        if (!file.IsCSharp || TestPaths.IsTest(file.Path) || file.HeadText is not { } head)
        {
            yield break;
        }

        HashSet<int> added = file.Added.Select(l => l.NewNumber!.Value).ToHashSet();
        foreach (Match call in RawCall().Matches(head))
        {
            int line = LineAt(head, call.Index);
            string argument = CallText(head, call.Index + call.Length - 1);
            IEnumerable<int> argumentLines = Enumerable.Range(line, argument.Count(c => c == '\n') + 1);
            if (!IsCommentLine(LineText(head, line)) && argumentLines.Any(added.Contains) && (argument.Contains("$\"", StringComparison.Ordinal) || argument.Contains("$@\"", StringComparison.Ordinal)
                || argument.Contains("@$\"", StringComparison.Ordinal) || Concatenated().IsMatch(argument)))
            {
                yield return new RedFlag(FlagKind.RawSql, file.Path, DiffSide.Right, line, $"`{call.Groups["m"].Value}` is given an interpolated or concatenated string.");
            }
        }
    }

    [GeneratedRegex(@"\b(?<m>FromSqlRaw|ExecuteSqlRaw|ExecuteSqlRawAsync|SqlQueryRaw)\s*(<[^>]*>)?\s*\(")]
    private static partial Regex RawCall();

    [GeneratedRegex(@"""\s*\+|\+\s*""")]
    private static partial Regex Concatenated();
}
