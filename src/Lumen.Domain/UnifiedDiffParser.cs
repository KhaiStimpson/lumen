using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Lumen.Domain;

/// <summary>Parses the output of <c>git diff</c> (unified format, one or many files).</summary>
public static partial class UnifiedDiffParser
{
    public sealed record ParsedFile(
        string Path,
        string? OldPath,
        FileChangeKind Kind,
        bool IsBinary,
        IReadOnlyList<DiffHunk> Hunks)
    {
        /// <summary>Git's similarity index for a rename or copy (100 when only the path changed).</summary>
        public int? Similarity { get; init; }

        /// <summary>The id of the head side's contents; null when git gave none (a pure rename).</summary>
        public string? HeadBlob { get; init; }

        public int Additions => Hunks.Sum(h => h.Lines.Count(l => l.Kind == DiffLineKind.Added));

        public int Deletions => Hunks.Sum(h => h.Lines.Count(l => l.Kind == DiffLineKind.Removed));
    }

    public static IReadOnlyList<ParsedFile> Parse(string diff)
    {
        List<ParsedFile> files = new();

        FileBuilder? file = null;
        HunkBuilder? hunk = null;
        bool skippingHunk = false;

        void FlushHunk()
        {
            if (hunk is not null && file is not null)
            {
                file.Hunks.Add(hunk.Build());
            }

            hunk = null;
            skippingHunk = false;
        }

        void FlushFile()
        {
            FlushHunk();
            if (file is not null)
            {
                files.Add(file.Build());
            }
        }

        // Read in place: a large diff's lines, split into an array of strings first, would all be held a second time.
        int next = 0;
        while (next <= diff.Length)
        {
            ReadOnlySpan<char> text = NextLine(diff, ref next);
            if (hunk is not null && IsHunkBody(text) && (hunk.IsOpen || text[0] == '\\'))
            {
                hunk.Add(text);
                continue;
            }

            if (skippingHunk && IsHunkBody(text))
            {
                continue;
            }

            string line = text.ToString();
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                FlushFile();
                file = new FileBuilder();
                if (SplitGitHeader(line["diff --git ".Length..]) is (string oldPath, string newPath))
                {
                    file.OldPath = oldPath;
                    file.Path = newPath;
                }

                continue;
            }

            if (file is null)
            {
                continue;
            }

            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                FlushHunk();
                hunk = ParseHunkHeader(line);

                // A header that cannot be read drops its hunk, so its body lines must not be taken for file headers.
                skippingHunk = hunk is null;

                continue;
            }

            if (hunk is null && !skippingHunk)
            {
                ParseFileHeader(file, line);
            }
        }

        FlushFile();
        return files;
    }

    /// <summary>The line at <paramref name="start"/> without its line end (LF or CRLF), leaving <paramref name="start"/> after it.</summary>
    private static ReadOnlySpan<char> NextLine(string diff, ref int start)
    {
        ReadOnlySpan<char> rest = diff.AsSpan(start);
        int end = rest.IndexOf('\n');
        if (end < 0)
        {
            start = diff.Length + 1;
            return rest;
        }

        start += end + 1;
        return end > 0 && rest[end - 1] == '\r' ? rest[..(end - 1)] : rest[..end];
    }

    private static bool IsHunkBody(ReadOnlySpan<char> line) =>
        line.Length > 0 && line[0] is ' ' or '+' or '-' or '\\';

    private static void ParseFileHeader(FileBuilder file, string line)
    {
        if (line.StartsWith("new file mode", StringComparison.Ordinal))
        {
            file.Kind = FileChangeKind.Added;
        }
        else if (line.StartsWith("deleted file mode", StringComparison.Ordinal))
        {
            file.Kind = FileChangeKind.Deleted;
        }
        else if (line.StartsWith("rename from ", StringComparison.Ordinal))
        {
            file.Kind = FileChangeKind.Renamed;
            file.OldPath = Unquote(line["rename from ".Length..]);
        }
        else if (line.StartsWith("rename to ", StringComparison.Ordinal))
        {
            file.Path = Unquote(line["rename to ".Length..]);
        }
        else if (line.StartsWith("copy from ", StringComparison.Ordinal))
        {
            file.IsCopy = true;
            file.OldPath = Unquote(line["copy from ".Length..]);
        }
        else if (line.StartsWith("copy to ", StringComparison.Ordinal))
        {
            file.Path = Unquote(line["copy to ".Length..]);
        }
        else if (line.StartsWith("similarity index ", StringComparison.Ordinal)
                 && int.TryParse(line["similarity index ".Length..].TrimEnd('%'), NumberStyles.None, CultureInfo.InvariantCulture, out int similarity))
        {
            file.Similarity = similarity;
        }
        else if (line.StartsWith("Binary files ", StringComparison.Ordinal) || line.StartsWith("GIT binary patch", StringComparison.Ordinal))
        {
            file.IsBinary = true;
        }
        else if (line.StartsWith("index ", StringComparison.Ordinal) && line.IndexOf("..", StringComparison.Ordinal) is > 0 and int dots)
        {
            file.HeadBlob = line[(dots + 2)..].Split(' ')[0];
        }
        else if (line.StartsWith("+++ ", StringComparison.Ordinal) && line != "+++ /dev/null")
        {
            file.Path = StripPrefix(Unquote(HeaderName(line)));
        }
        else if (line.StartsWith("--- ", StringComparison.Ordinal) && line != "--- /dev/null")
        {
            file.OldPath = StripPrefix(Unquote(HeaderName(line)));
        }
    }

    /// <summary>Git ends an unquoted name that has a space with a tab; a tab that is part of a name is always quoted.</summary>
    private static string HeaderName(string line) => line.EndsWith('\t') ? line[4..^1] : line[4..];

    /// <summary>
    /// Splits the names after <c>diff --git </c>. Unquoted names may contain spaces, so the split is ambiguous; like git,
    /// prefer the split where both sides name the same file, which is always the case when no rename or copy follows.
    /// </summary>
    private static (string OldPath, string NewPath)? SplitGitHeader(string names)
    {
        if (names.StartsWith('"'))
        {
            int end = QuotedEnd(names, 0);
            return end > 0 && end + 1 < names.Length && names[end + 1] == ' '
                ? (StripPrefix(Unquote(names[..(end + 1)])), StripPrefix(Unquote(names[(end + 2)..])))
                : null;
        }

        if (names.EndsWith('"'))
        {
            for (int space = names.IndexOf(" \"", StringComparison.Ordinal); space >= 0; space = names.IndexOf(" \"", space + 1, StringComparison.Ordinal))
            {
                if (QuotedEnd(names, space + 1) == names.Length - 1)
                {
                    return (StripPrefix(names[..space]), StripPrefix(Unquote(names[(space + 1)..])));
                }
            }
        }

        int middle = names.Length / 2;
        if (names.Length % 2 == 1 && names[middle] == ' ')
        {
            string left = names[..middle];
            string right = names[(middle + 1)..];
            if (left.StartsWith("a/", StringComparison.Ordinal) && right.StartsWith("b/", StringComparison.Ordinal) && left[2..] == right[2..])
            {
                return (left[2..], right[2..]);
            }

            if (left == right)
            {
                return (left, right);
            }
        }

        int split = names.IndexOf(" b/", StringComparison.Ordinal);
        return names.StartsWith("a/", StringComparison.Ordinal) && split > 2
            ? (names[2..split], names[(split + 3)..])
            : null;
    }

    /// <summary>The index of the quote that closes the quoted name starting at <paramref name="start"/>, or -1.</summary>
    private static int QuotedEnd(string text, int start)
    {
        for (int i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == '"')
            {
                return i;
            }
        }

        return -1;
    }

    private static string StripPrefix(string path) =>
        path.StartsWith("a/", StringComparison.Ordinal) || path.StartsWith("b/", StringComparison.Ordinal) ? path[2..] : path;

    /// <summary>Decodes git's C-style quoting, e.g. <c>"caf\303\251.md"</c> → <c>café.md</c>.</summary>
    private static string Unquote(string path)
    {
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"')
        {
            return path;
        }

        List<byte> bytes = new(path.Length);
        int last = path.Length - 1;
        int i = 1;
        while (i < last)
        {
            if (path[i] != '\\' || i + 1 >= last)
            {
                // Encode the whole run up to the next escape, so a surrogate pair stays one character.
                int next = path.IndexOf('\\', i + 1, last - i - 1);
                int runEnd = next < 0 ? last : next;
                bytes.AddRange(Encoding.UTF8.GetBytes(path, i, runEnd - i));
                i = runEnd;
                continue;
            }

            char escaped = path[i + 1];
            if (IsOctalByte(path, i + 1, last))
            {
                bytes.Add((byte)(((escaped - '0') * 64) + ((path[i + 2] - '0') * 8) + (path[i + 3] - '0')));
                i += 4;
                continue;
            }

            if (escaped is >= '0' and <= '9')
            {
                // Not an octal byte git could have written: keep the backslash and let the digits follow as text.
                bytes.Add((byte)'\\');
                i++;
                continue;
            }

            bytes.Add((byte)(escaped switch
            {
                'n' => '\n',
                't' => '\t',
                'r' => '\r',
                'a' => '\a',
                'b' => '\b',
                'f' => '\f',
                'v' => '\v',
                _ => escaped,
            }));
            i += 2;
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    /// <summary>Git writes a byte as exactly three octal digits, \000 to \377.</summary>
    private static bool IsOctalByte(string path, int start, int end) =>
        start + 2 < end
        && path[start] is >= '0' and <= '3'
        && path[start + 1] is >= '0' and <= '7'
        && path[start + 2] is >= '0' and <= '7';

    /// <summary>Reads a hunk header, or null when it is malformed or a line number it implies does not fit in an int.</summary>
    private static HunkBuilder? ParseHunkHeader(string line)
    {
        Match m = HunkHeader().Match(line);
        if (!m.Success
            || !TryNumber(m.Groups["os"], 0, out int oldStart)
            || !TryNumber(m.Groups["oc"], 1, out int oldCount)
            || !TryNumber(m.Groups["ns"], 0, out int newStart)
            || !TryNumber(m.Groups["nc"], 1, out int newCount)
            || (long)oldStart + oldCount - 1 > int.MaxValue
            || (long)newStart + newCount - 1 > int.MaxValue)
        {
            return null;
        }

        return new HunkBuilder(oldStart, oldCount, newStart, newCount, line);
    }

    private static bool TryNumber(Group group, int absent, out int value)
    {
        if (!group.Success)
        {
            value = absent;
            return true;
        }

        return int.TryParse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    [GeneratedRegex(@"^@@ -(?<os>[0-9]+)(,(?<oc>[0-9]+))? \+(?<ns>[0-9]+)(,(?<nc>[0-9]+))? @@", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HunkHeader();

    private sealed class FileBuilder
    {
        public string Path { get; set; } = "";

        public string? OldPath { get; set; }

        public FileChangeKind Kind { get; set; } = FileChangeKind.Modified;

        public bool IsBinary { get; set; }

        public int? Similarity { get; set; }

        public string? HeadBlob { get; set; }

        /// <summary>
        /// A copy has no kind of its own: it is reported as a modified file with the copy's source as its old path, because
        /// its hunks are a diff against that source, which is how a modified file with an old path is read.
        /// </summary>
        public bool IsCopy { get; set; }

        public List<DiffHunk> Hunks { get; } = [];

        private bool KeepsOldPath => Kind is FileChangeKind.Renamed or FileChangeKind.Deleted || (IsCopy && Kind == FileChangeKind.Modified);

        public ParsedFile Build() => new(
            Path,
            KeepsOldPath ? OldPath : null,
            Kind,
            IsBinary,
            Hunks)
        {
            Similarity = Kind == FileChangeKind.Renamed || (IsCopy && Kind == FileChangeKind.Modified) ? Similarity : null,
            HeadBlob = HeadBlob,
        };
    }

    private sealed class HunkBuilder
    {
        private readonly int _oldStart;
        private readonly int _oldCount;
        private readonly int _newStart;
        private readonly int _newCount;
        private readonly string _header;
        private readonly List<DiffLine> _lines = [];
        private long _old;
        private long _new;

        public HunkBuilder(int oldStart, int oldCount, int newStart, int newCount, string header)
        {
            (_oldStart, _oldCount, _newStart, _newCount, _header) = (oldStart, oldCount, newStart, newCount, header);
            (_old, _new) = (oldStart, newStart);
        }

        /// <summary>True while the hunk still expects lines according to its header counts.</summary>
        public bool IsOpen => OldOpen || NewOpen;

        // The header is checked so that every line inside the counts has a number that fits in an int.
        private bool OldOpen => _old < (long)_oldStart + _oldCount;

        private bool NewOpen => _new < (long)_newStart + _newCount;

        /// <summary>Adds a body line; a line past its side's count is dropped, as it has no line number to take.</summary>
        public void Add(ReadOnlySpan<char> line)
        {
            switch (line[0])
            {
                case '+' when NewOpen:
                    _lines.Add(new DiffLine(DiffLineKind.Added, null, (int)_new++, line[1..].ToString()));
                    break;
                case '-' when OldOpen:
                    _lines.Add(new DiffLine(DiffLineKind.Removed, (int)_old++, null, line[1..].ToString()));
                    break;
                case ' ' when OldOpen && NewOpen:
                    _lines.Add(new DiffLine(DiffLineKind.Context, (int)_old++, (int)_new++, line[1..].ToString()));
                    break;
                default:
                    // "\ No newline at end of file" carries no content.
                    break;
            }
        }

        public DiffHunk Build() => new(_oldStart, _oldCount, _newStart, _newCount, _header, _lines);
    }
}
