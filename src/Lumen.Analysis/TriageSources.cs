using System.Text;
using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>Base (merge-base) and head texts of the changed files, keyed by head path.</summary>
public sealed class TriageSources(IReadOnlyDictionary<string, string> baseTexts, IReadOnlyDictionary<string, string> headTexts)
{
    /// <summary>Files larger than this are not loaded; their hunks simply are not proven mechanical.</summary>
    public const int MaxFileChars = 1_000_000;

    public static readonly TriageSources None = new(new Dictionary<string, string>(), new Dictionary<string, string>());

    public string? Base(string path) => baseTexts.TryGetValue(path, out string? text) ? text : null;

    public string? Head(string path) => headTexts.TryGetValue(path, out string? text) ? text : null;

    public IEnumerable<string> Paths => headTexts.Keys.Union(baseTexts.Keys, StringComparer.Ordinal);

    /// <summary>Reads both sides of every changed, non-binary, non-mechanical file (and migrations). A file that cannot be read is left out.</summary>
    public static async Task<TriageSources> LoadAsync(PullRequestSnapshot snapshot, IPullRequestCheckout checkout, CancellationToken cancellationToken)
    {
        // Migrations are mechanical files, but their dangerous operations are pulled out, so they are read too.
        List<ChangedFile> files = snapshot.Files.Where(f => !f.IsBinary && (!f.Mechanical.IsMechanical || f.Mechanical.Reason == "Database migration")).ToList();
        List<ChangedFile> baseFiles = files.Where(f => f.Kind != FileChangeKind.Added).ToList();
        List<ChangedFile> headFiles = files.Where(f => f.Kind != FileChangeKind.Deleted).ToList();
        try
        {
            IReadOnlyDictionary<string, string> baseRead = await checkout.ReadBaseFilesAsync([.. baseFiles.Select(f => f.OldPath ?? f.Path)], cancellationToken).ConfigureAwait(false);
            IReadOnlyDictionary<string, string> headRead = await checkout.ReadHeadFilesAsync([.. headFiles.Select(f => f.Path)], cancellationToken).ConfigureAwait(false);
            Dictionary<string, string> baseTexts = baseFiles
                .Where(f => baseRead.TryGetValue(f.OldPath ?? f.Path, out string? t) && t.Length <= MaxFileChars)
                .ToDictionary(f => f.Path, f => baseRead[f.OldPath ?? f.Path], StringComparer.Ordinal);
            Dictionary<string, string> headTexts = headFiles
                .Where(f => headRead.TryGetValue(f.Path, out string? t) && t.Length <= MaxFileChars)
                .ToDictionary(f => f.Path, f => headRead[f.Path], StringComparer.Ordinal);
            return new TriageSources(baseTexts, headTexts);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Unreadable sources only cost proofs; hunks fall back to "not mechanical".
            return None;
        }
    }
}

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

        List<(string Content, string Ending)> replacement = new List<(string Content, string Ending)>();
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
        StringBuilder sb = new StringBuilder(baseText.Length + 256);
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
        List<(string, string)> lines = new List<(string, string)>();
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
