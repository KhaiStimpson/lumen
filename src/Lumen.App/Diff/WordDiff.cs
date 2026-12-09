namespace Lumen.App.Diff;

/// <summary>A changed run inside one line: 0-based column (UTF-16, a tab is one column) and length.</summary>
public readonly record struct LineSpan(int Column, int Length);

/// <summary>
/// Word-level diff of a removed line against the added line that replaced it. Lines are split into words
/// (identifier runs), whitespace runs, operator runs and single punctuation characters; the longest common subsequence of those
/// tokens is kept and the rest is marked. A pair that is mostly different gets nothing (no confetti), and whitespace
/// differences only show when they are the only difference.
/// </summary>
public static class WordDiff
{
    /// <summary>Lines with more tokens than this are left whole (the comparison is quadratic).</summary>
    public const int MaxTokens = 400;

    /// <summary>At least this share of each line's non-whitespace text must be unchanged for words to be marked.</summary>
    public const double MinUnchangedShare = 0.4;

    /// <summary>The changed segments on each side, or null when the pair should be shown as whole lines.</summary>
    public static (IReadOnlyList<LineSpan> Removed, IReadOnlyList<LineSpan> Added)? Compare(string removed, string added)
    {
        if (removed == added)
        {
            return null;
        }

        List<Token> a = Tokenize(removed);
        List<Token> b = Tokenize(added);
        if (a.Count == 0 || b.Count == 0 || a.Count > MaxTokens || b.Count > MaxTokens)
        {
            return null;
        }

        (bool[] keepA, bool[] keepB) = Common(a, b, removed, added);
        bool onlyWhitespace = Changed(a, keepA).All(t => t.IsWhitespace) && Changed(b, keepB).All(t => t.IsWhitespace);

        // Whitespace runs that differ beside real changes are noise; on their own they are the change.
        List<LineSpan> markedA = Segments(a, keepA, includeWhitespace: onlyWhitespace);
        List<LineSpan> markedB = Segments(b, keepB, includeWhitespace: onlyWhitespace);
        if (markedA.Count == 0 && markedB.Count == 0)
        {
            return null;
        }

        if (!onlyWhitespace && (UnchangedShare(a, keepA) < MinUnchangedShare || UnchangedShare(b, keepB) < MinUnchangedShare))
        {
            return null;
        }

        return (markedA, markedB);
    }

    internal readonly record struct Token(int Start, int Length, bool IsWhitespace);

    internal static List<Token> Tokenize(string text)
    {
        List<Token> tokens = new List<Token>();
        int i = 0;
        while (i < text.Length)
        {
            int start = i;
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                tokens.Add(new Token(start, i - start, true));
            }
            else if (IsWordChar(c))
            {
                while (i < text.Length && IsWordChar(text[i]))
                {
                    i++;
                }

                tokens.Add(new Token(start, i - start, false));
            }
            else if (IsOperatorChar(c))
            {
                // "==", "!=", "=>", "&&" read as one operator, so "==" → "!=" marks the whole operator.
                while (i < text.Length && IsOperatorChar(text[i]))
                {
                    i++;
                }

                tokens.Add(new Token(start, i - start, false));
            }
            else
            {
                // A surrogate pair stays whole.
                i += char.IsHighSurrogate(c) && i + 1 < text.Length ? 2 : 1;
                tokens.Add(new Token(start, i - start, false));
            }
        }

        return tokens;
    }

    internal static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static bool IsOperatorChar(char c) => c is '=' or '!' or '<' or '>' or '+' or '-' or '*' or '/' or '%' or '&' or '|' or '^' or '~' or '?' or ':';

    private static (bool[] KeepA, bool[] KeepB) Common(List<Token> a, List<Token> b, string textA, string textB)
    {
        bool Same(int i, int j) => a[i].IsWhitespace && b[j].IsWhitespace
            ? textA.AsSpan(a[i].Start, a[i].Length).SequenceEqual(textB.AsSpan(b[j].Start, b[j].Length))
            : !a[i].IsWhitespace && !b[j].IsWhitespace && textA.AsSpan(a[i].Start, a[i].Length).SequenceEqual(textB.AsSpan(b[j].Start, b[j].Length));

        // Classic LCS table from the end, so the walk below reads forwards.
        int n = a.Count;
        int m = b.Count;
        int[,] table = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                table[i, j] = Same(i, j) ? table[i + 1, j + 1] + 1 : Math.Max(table[i + 1, j], table[i, j + 1]);
            }
        }

        bool[] keepA = new bool[n];
        bool[] keepB = new bool[m];
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (Same(x, y))
            {
                keepA[x++] = true;
                keepB[y++] = true;
            }
            else if (table[x + 1, y] >= table[x, y + 1])
            {
                x++;
            }
            else
            {
                y++;
            }
        }

        return (keepA, keepB);
    }

    private static IEnumerable<Token> Changed(List<Token> tokens, bool[] keep) => tokens.Where((_, i) => !keep[i]);

    /// <summary>Adjacent changed tokens merge into one segment; a whitespace run between two changes joins them.</summary>
    private static List<LineSpan> Segments(List<Token> tokens, bool[] keep, bool includeWhitespace)
    {
        List<LineSpan> segments = new List<LineSpan>();
        int start = -1, end = -1;
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            bool changed = !keep[i] && (includeWhitespace || !token.IsWhitespace);
            bool bridge = !changed && token.IsWhitespace && start >= 0 && i + 1 < tokens.Count && !keep[i + 1] && !tokens[i + 1].IsWhitespace;
            if (changed || bridge)
            {
                if (start < 0)
                {
                    start = token.Start;
                }

                end = token.Start + token.Length;
            }
            else if (start >= 0)
            {
                segments.Add(new LineSpan(start, end - start));
                start = -1;
            }
        }

        if (start >= 0)
        {
            segments.Add(new LineSpan(start, end - start));
        }

        return segments;
    }

    private static double UnchangedShare(List<Token> tokens, bool[] keep)
    {
        int total = 0, kept = 0;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].IsWhitespace)
            {
                continue;
            }

            total += tokens[i].Length;
            kept += keep[i] ? tokens[i].Length : 0;
        }

        return total == 0 ? 1 : (double)kept / total;
    }
}
