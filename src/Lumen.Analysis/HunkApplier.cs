using System.Text;
using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>Applies a single hunk to the base text, so a proof can compare "base" with "base plus only this hunk".</summary>
public static class HunkApplier
{
    /// <summary>The base text with only <paramref name="hunk"/> applied; null when the hunk's context does not match the base.</summary>
    public static string? ApplyToBase(string baseText, DiffHunk hunk)
    {
        List<(string Content, string Ending)> lines = SplitKeepingEndings(baseText);
        string defaultEnding = lines.Select(l => l.Ending).FirstOrDefault(e => e.Length > 0) ?? "\n";
        int index = hunk.OldCount == 0 ? hunk.OldStart : hunk.OldStart - 1;
        if (index < 0 || index > lines.Count)
        {
            return null;
        }

        List<(string Content, string Ending)> replacement = new();
        int consumed = 0;
        foreach (DiffLine line in hunk.Lines)
        {
            if (line.Kind == DiffLineKind.Added)
            {
                replacement.Add((line.Text.TrimEnd('\r'), defaultEnding));
                continue;
            }

            int at = index + consumed;
            if (at >= lines.Count || !string.Equals(lines[at].Content.TrimEnd('\r'), line.Text.TrimEnd('\r'), StringComparison.Ordinal))
            {
                return null;
            }

            consumed++;
            if (line.Kind == DiffLineKind.Context)
            {
                replacement.Add(lines[at]);
            }
        }

        // An added line that lands at the very end of a file without a final newline must not glue onto what follows.
        StringBuilder sb = new(baseText.Length + 256);
        foreach ((string content, string ending) in lines.Take(index))
        {
            sb.Append(content).Append(ending);
        }

        List<(string Content, string Ending)> tail = lines.Skip(index + consumed).ToList();
        for (int i = 0; i < replacement.Count; i++)
        {
            (string content, string ending) = replacement[i];
            sb.Append(content);
            sb.Append(ending.Length == 0 && (i < replacement.Count - 1 || tail.Count > 0) ? defaultEnding : ending);
        }

        foreach ((string content, string ending) in tail)
        {
            sb.Append(content).Append(ending);
        }

        return sb.ToString();
    }

    private static List<(string Content, string Ending)> SplitKeepingEndings(string text)
    {
        List<(string, string)> lines = new();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                bool hasCr = i > start && text[i - 1] == '\r';
                lines.Add((text[start..(hasCr ? i - 1 : i)], hasCr ? "\r\n" : "\n"));
                start = i + 1;
            }
        }

        if (start < text.Length)
        {
            lines.Add((text[start..], ""));
        }

        return lines;
    }
}
