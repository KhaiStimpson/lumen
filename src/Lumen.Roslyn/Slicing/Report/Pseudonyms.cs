namespace Lumen.Roslyn.Slicing.Report;

/// <summary>
/// Per-report stand-ins for names: files "F1"…, folder segments "d1"…, other values "V1"…. Numbers are handed out in a
/// shuffled order, so they say nothing about the names (no hashes: a short name is easy to recover from its hash). A
/// folder segment gets the same stand-in wherever it appears, so folders that match can still be seen to match.
/// </summary>
internal sealed class Pseudonyms
{
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _segments = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _assigned = new(StringComparer.OrdinalIgnoreCase);

    public Pseudonyms(IEnumerable<string> paths, Random random)
    {
        List<string> distinct = paths.Distinct(StringComparer.Ordinal).ToList();
        List<string> order = Shuffled(distinct, random);
        for (int i = 0; i < order.Count; i++)
        {
            _files[order[i]] = Add($"F{i + 1}");
        }

        List<string> segments = distinct.SelectMany(p => p.Split('/')[..^1]).Select(BaseOf).Where(s => s.Length > 0 && ReportAllowlist.Folder(s) is null)
            .Distinct(StringComparer.Ordinal).ToList();
        List<string> segmentOrder = Shuffled(segments, random);
        for (int i = 0; i < segmentOrder.Count; i++)
        {
            _segments[segmentOrder[i]] = Add($"d{i + 1}");
        }
    }

    /// <summary>Every stand-in handed out; the leak check knows these are not names.</summary>
    public IReadOnlySet<string> Assigned => _assigned;

    public bool IsFile(string path) => _files.ContainsKey(path);

    public string File(string path) => _files.TryGetValue(path, out string? name) ? name : throw new KeyNotFoundException("A file without a pseudonym.");

    /// <summary>The folder above a file: allowlisted segments kept, the rest stand-ins, a ".Tests" suffix kept.</summary>
    public string Folder(string path)
    {
        string[] segments = path.Split('/')[..^1];
        return string.Join('/', segments.Select(s =>
        {
            if (ReportAllowlist.Folder(s) is { } kept)
            {
                return kept;
            }

            string core = BaseOf(s);
            string suffix = s.Length > core.Length ? s[core.Length..] : "";
            string stand = ReportAllowlist.Folder(core) ?? (_segments.TryGetValue(core, out string? name) ? name : "d0");
            return stand + (suffix.Equals(".Tests", StringComparison.OrdinalIgnoreCase) ? ".Tests" : suffix.Length > 0 ? ".Test" : "");
        }));
    }

    /// <summary>A stand-in for any other value ("V3"): the same value always gets the same one within a report.</summary>
    public string Value(string value)
    {
        if (!_values.TryGetValue(value, out string? name))
        {
            _values[value] = name = Add($"V{_values.Count + 1}");
        }

        return name;
    }

    /// <summary>Registers a stand-in made elsewhere (slice "S3", section "H2").</summary>
    public string Add(string name)
    {
        _assigned.Add(name);
        return name;
    }

    /// <summary>"Shop.Web.Tests" → "Shop.Web": a test project's folder shares its stand-in with the project it tests.</summary>
    private static string BaseOf(string segment)
    {
        foreach (string suffix in new[] { ".Tests", ".Test" })
        {
            if (segment.Length > suffix.Length && segment.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return segment[..^suffix.Length];
            }
        }

        return segment;
    }

    private static List<string> Shuffled(List<string> items, Random random)
    {
        List<string> order = new List<string>(items);
        for (int i = order.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (order[i], order[j]) = (order[j], order[i]);
        }

        return order;
    }
}
