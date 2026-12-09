using System.Text.RegularExpressions;

namespace Lumen.App.Diff;

/// <summary>How find in file matches: Visual Studio's Match case (Alt+C), Match whole word (Alt+W) and Use regular expressions (Alt+E).</summary>
public sealed record SearchOptions(bool MatchCase = false, bool WholeWord = false, bool UseRegex = false);

/// <summary>Matches in a document, or a written reason there are none (an invalid or too slow pattern).</summary>
public sealed record SearchResult(IReadOnlyList<FindMatch> Matches, string? Error)
{
    public static readonly SearchResult Empty = new([], null);
}

/// <summary>
/// Find in file over a <see cref="DiffDocument"/>'s text: line by line (a match never spans lines), skipping card
/// placeholder and hunk header rows. Columns are offsets into the line, so a tab counts as one column.
/// </summary>
public static class TextSearch
{
    /// <summary>A regular expression gets this long per line before the search gives up with a written reason.</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    public static SearchResult Search(DiffDocument document, string query, SearchOptions options)
    {
        if (query.Length == 0)
        {
            return SearchResult.Empty;
        }

        Regex regex;
        try
        {
            string pattern = options.UseRegex ? query : Regex.Escape(query);
            if (options.WholeWord)
            {
                // A word boundary only means something next to a word character; "(x)" as a whole word still matches.
                pattern = $"(?<![\\w]){pattern}(?![\\w])";
            }

            RegexOptions flags = RegexOptions.CultureInvariant | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase);
            regex = new Regex(pattern, flags, RegexTimeout);
        }
        catch (ArgumentException ex)
        {
            return new SearchResult([], "Invalid pattern: " + Describe(ex));
        }

        List<FindMatch> matches = new List<FindMatch>();
        string[] lines = document.Text.Split('\n');
        try
        {
            for (int i = 0; i < lines.Length; i++)
            {
                if (document.RowAt(i + 1)?.Kind is DiffRowKind.Card or DiffRowKind.HunkHeader)
                {
                    continue;
                }

                for (Match match = regex.Match(lines[i]); match.Success; match = match.NextMatch())
                {
                    // An empty match (e.g. "^" or "a*") would mark nothing; skip it.
                    if (match.Length > 0)
                    {
                        matches.Add(new FindMatch(i + 1, match.Index, match.Length));
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new SearchResult([], "The pattern took too long on this file; try a simpler one.");
        }

        return new SearchResult(matches, null);
    }

    /// <summary>"Invalid pattern '(' at offset 1. Not enough )'s." → "not enough )'s".</summary>
    private static string Describe(ArgumentException ex)
    {
        if (ex is RegexParseException parse)
        {
            string? reason = parse.Error switch
            {
                RegexParseError.InsufficientClosingParentheses => "a ( has no matching )",
                RegexParseError.InsufficientOpeningParentheses => "a ) has no matching (",
                RegexParseError.UnterminatedBracket => "a [ has no matching ]",
                RegexParseError.QuantifierAfterNothing => "a quantifier (* + ? {}) follows nothing",
                RegexParseError.UnescapedEndingBackslash => "the pattern ends with a lone \\",
                _ => null,
            };
            if (reason is not null)
            {
                return reason;
            }
        }

        string message = ex.Message;
        int cut = message.LastIndexOf(". ", StringComparison.Ordinal);
        return (cut >= 0 ? message[(cut + 2)..] : message).TrimEnd('.');
    }
}
