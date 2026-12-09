using System.Globalization;
using System.Text;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>Where a row came from: the inbox section it sits in, or the local branches list.</summary>
public enum InboxRowSource
{
    Requested,
    Mine,
    Watched,
    Local,
}

/// <summary>Three-valued match: a row without an analysis can't answer <c>toread:</c>, <c>touches:</c> or <c>flags:</c>.</summary>
public enum QueryMatch
{
    No,
    Yes,
    Unknown,
}

/// <summary>One row of the inbox workbench: a pull request or a local branch, flattened for filtering.</summary>
public sealed record InboxRow
{
    private static readonly HashSet<string> Bots = new(StringComparer.OrdinalIgnoreCase) { "dependabot", "renovate", "github-actions", "snyk-bot", "mergify" };

    public required string Key { get; init; }

    /// <summary>What opening it takes: "owner/name#12", or empty for a local branch (opened by <see cref="Local"/>).</summary>
    public string Reference { get; init; } = "";

    public InboxRowSource Source { get; init; }

    public string Title { get; init; } = "";

    public int Number { get; init; }

    /// <summary>"owner/name"; for a local branch, the clone's folder name.</summary>
    public string Repository { get; init; } = "";

    public string Branch { get; init; } = "";

    public string Author { get; init; } = "";

    public bool Unread { get; init; }

    public bool IsNew { get; init; }

    public bool IsDraft { get; init; }

    public InboxCheckState Checks { get; init; }

    /// <summary>Null for a local branch.</summary>
    public InboxReviewState? Review { get; init; }

    public DateTimeOffset Updated { get; init; }

    public int ChangedLines { get; init; }

    public ReviewProgress Progress { get; init; } = new();

    public string Url { get; init; } = "";

    public InboxItem? Item { get; init; }

    public LocalBranchItem? Local { get; init; }

    public bool Analysed => Progress.Analysed;

    public bool IsBot => Author.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase) || Bots.Contains(Author);

    public static InboxRow From(InboxItem item, InboxRowSource source) => new()
    {
        Key = $"{item.PullRequest.Owner}/{item.PullRequest.Name}#{item.PullRequest.Number}".ToLowerInvariant(),
        Reference = $"{item.PullRequest.Owner}/{item.PullRequest.Name}#{item.PullRequest.Number}",
        Source = source,
        Title = item.Title,
        Number = item.PullRequest.Number,
        Repository = $"{item.PullRequest.Owner}/{item.PullRequest.Name}",
        Author = item.Author,
        Unread = item.Unread,
        IsNew = item.IsNew,
        IsDraft = item.IsDraft,
        Checks = item.Checks,
        Review = item.Review,
        Updated = item.UpdatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue,
        ChangedLines = item.Progress is { ChangedLines: > 0 } p ? p.ChangedLines : item.Additions + item.Deletions,
        Progress = item.Progress ?? new ReviewProgress { ChangedLines = item.Additions + item.Deletions },
        Url = item.Url,
        Item = item,
    };

    public static InboxRow From(LocalBranchItem item)
    {
        string path = item.Ref.ClonePath.TrimEnd('\\', '/');
        string folder = path[(Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/')) + 1)..];
        string head = item.Ref.WorkingTree ? "Working tree" : item.Ref.HeadRef;
        return new InboxRow
        {
            Key = $"local:{path}@{head}..{item.Ref.BaseRef}".ToLowerInvariant(),
            Source = InboxRowSource.Local,
            Title = head,
            Repository = folder,
            Branch = item.Ref.WorkingTree ? "" : item.Ref.HeadRef,
            Updated = item.LastOpenedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue,
            ChangedLines = item.Progress?.ChangedLines ?? 0,
            Progress = item.Progress ?? new ReviewProgress(),
            Local = item,
        };
    }
}

/// <summary>What a query is evaluated against besides the row: who "me" is and what "now" is.</summary>
public sealed record QueryContext(string Viewer, DateTimeOffset Now);

/// <summary>
/// One term of an inbox query: <c>checks:failing,pending</c> (alternatives, any may match), <c>-author:bot</c>
/// (excluded) or a free-text word (<see cref="Key"/> empty).
/// </summary>
public sealed record QueryTerm(string Key, IReadOnlyList<string> Values, bool Negated)
{
    public bool IsText => Key.Length == 0;

    /// <summary>A key with no value yet ("checks:" while typing) filters nothing.</summary>
    public bool IsEmpty => Values.Count == 0;

    public override string ToString() => IsText
        ? (Negated ? "-" : "") + Quote(Values.Count == 0 ? "" : Values[0])
        : $"{(Negated ? "-" : "")}{Key}:{string.Join(',', Values.Select(Quote))}";

    private static string Quote(string value) => value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}

/// <summary>A suggestion for the word being typed: a key ("checks:") or a value with how many rows it would leave.</summary>
public sealed record QuerySuggestion(string Insert, string Label, string Detail, int? Count, bool IsKey);

/// <summary>
/// The inbox filter language: space-separated terms that must all match, comma-separated
/// alternatives inside a term, a leading <c>-</c> to exclude, anything that is not a known <c>key:value</c> is free text.
/// </summary>
public sealed class InboxQuery
{
    public static readonly IReadOnlyList<(string Key, string Detail)> KeyHelp =
    [
        ("repo", "repository name or owner/name"),
        ("author", "author login; me is you"),
        ("is", "unread, new, draft, mine, requested, watched, local, stale, bot"),
        ("review", "awaiting, approved, changes, none"),
        ("checks", "failing, pending, passing, none"),
        ("toread", "lines to read after folding, e.g. <200"),
        ("changed", "changed lines, e.g. >5000"),
        ("touches", "a changed path or slice title contains"),
        ("flags", "has a red flag (any, or a kind)"),
        ("updated", "last activity, e.g. <7d"),
    ];

    public static readonly IReadOnlyList<string> IsValues = ["unread", "new", "draft", "mine", "requested", "watched", "local", "stale", "bot"];

    public static readonly IReadOnlyList<string> ReviewValues = ["awaiting", "approved", "changes", "none"];

    public static readonly IReadOnlyList<string> CheckValues = ["failing", "pending", "passing", "none"];

    private static readonly HashSet<string> Keys = new(KeyHelp.Select(k => k.Key), StringComparer.OrdinalIgnoreCase);

    private InboxQuery(IReadOnlyList<QueryTerm> terms) => Terms = terms;

    public static InboxQuery Empty { get; } = new([]);

    public IReadOnlyList<QueryTerm> Terms { get; }

    /// <summary>The free-text words (not negated), for highlighting.</summary>
    public IEnumerable<string> Words => Terms.Where(t => t.IsText && !t.Negated && t.Values.Count > 0).Select(t => t.Values[0]);

    public bool IsEmpty => Terms.All(t => t.IsEmpty);

    public static bool IsKey(string key) => Keys.Contains(key);

    public static InboxQuery Parse(string? text) => new([.. Tokens(text ?? "").Select(ParseTerm).Where(t => t is not null).Select(t => t!)]);

    public static QueryTerm? ParseTerm(string token)
    {
        if (token.Length == 0 || token == "-")
        {
            return null;
        }

        bool negated = token.Length > 1 && token[0] == '-';
        string body = negated ? token[1..] : token;
        int colon = body.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && IsKey(body[..colon]))
        {
            List<string> values = SplitValues(body[(colon + 1)..]);
            return new QueryTerm(body[..colon].ToLowerInvariant(), values, negated);
        }

        return new QueryTerm("", [Unquote(body)], negated);
    }

    public override string ToString() => string.Join(' ', Terms);

    public InboxQuery Without(QueryTerm term) => new([.. Terms.Where(t => !ReferenceEquals(t, term))]);

    public InboxQuery With(QueryTerm term) => new([.. Terms, term]);

    /// <summary>Adds the value to the key's (not negated) term, or removes it if present; drops the term when it empties.</summary>
    public InboxQuery Toggle(string key, string value)
    {
        QueryTerm? existing = Terms.FirstOrDefault(t => t.Key == key && !t.Negated);
        if (existing is null)
        {
            return With(new QueryTerm(key, [value], false));
        }

        List<string> values = existing.Values.Contains(value, StringComparer.OrdinalIgnoreCase)
            ? existing.Values.Where(v => !v.Equals(value, StringComparison.OrdinalIgnoreCase)).ToList()
            : [.. existing.Values, value];
        return new([.. Terms.SelectMany(t => !ReferenceEquals(t, existing) ? [t] : values.Count == 0 ? [] : new[] { t with { Values = values } })]);
    }

    /// <summary>Whether the exact token ("is:unread", "-is:bot") is one of the terms.</summary>
    public bool Has(string token) => ParseTerm(token) is { } wanted && Terms.Any(t => Same(t, wanted));

    /// <summary>Adds the token as its own term, or removes it if present.</summary>
    public InboxQuery ToggleToken(string token)
    {
        QueryTerm wanted = ParseTerm(token)!;
        QueryTerm? found = Terms.FirstOrDefault(t => Same(t, wanted));
        return found is null ? With(wanted) : Without(found);
    }

    private static bool Same(QueryTerm a, QueryTerm b) =>
        a.Key == b.Key && a.Negated == b.Negated && a.Values.Count == b.Values.Count
        && a.Values.Zip(b.Values).All(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase));

    // ------------------------------------------------------------------ matching

    public QueryMatch Match(InboxRow row, QueryContext context)
    {
        bool unknown = false;
        foreach (QueryTerm term in Terms)
        {
            switch (Match(term, row, context))
            {
                case QueryMatch.No:
                    return QueryMatch.No;
                case QueryMatch.Unknown:
                    unknown = true;
                    break;
            }
        }

        return unknown ? QueryMatch.Unknown : QueryMatch.Yes;
    }

    public static QueryMatch Match(QueryTerm term, InboxRow row, QueryContext context)
    {
        if (term.IsEmpty)
        {
            return QueryMatch.Yes;
        }

        QueryMatch result = QueryMatch.No;
        foreach (string value in term.Values)
        {
            QueryMatch one = MatchValue(term.Key, value, row, context);
            if (one == QueryMatch.Yes)
            {
                result = QueryMatch.Yes;
                break;
            }

            if (one == QueryMatch.Unknown)
            {
                result = QueryMatch.Unknown;
            }
        }

        return !term.Negated ? result : result switch
        {
            QueryMatch.Yes => QueryMatch.No,
            QueryMatch.No => QueryMatch.Yes,
            _ => QueryMatch.Unknown,
        };
    }

    private static QueryMatch MatchValue(string key, string value, InboxRow row, QueryContext context)
    {
        static QueryMatch Is(bool yes) => yes ? QueryMatch.Yes : QueryMatch.No;
        string v = value.Trim();
        switch (key)
        {
            case "":
                string hay = $"{row.Title} {row.Repository} {row.Author} {row.Branch} #{row.Number.ToString(CultureInfo.InvariantCulture)}";
                return Is(hay.Contains(v, StringComparison.OrdinalIgnoreCase));
            case "repo":
                if (v.EndsWith("/*", StringComparison.Ordinal))
                {
                    return Is(row.Repository.StartsWith(v[..^1], StringComparison.OrdinalIgnoreCase));
                }

                string name = row.Repository[(row.Repository.IndexOf('/', StringComparison.Ordinal) + 1)..];
                return Is(row.Repository.Equals(v, StringComparison.OrdinalIgnoreCase) || name.Equals(v, StringComparison.OrdinalIgnoreCase));
            case "author":
                return Is(v.Equals("me", StringComparison.OrdinalIgnoreCase)
                    ? row.Author.Equals(context.Viewer, StringComparison.OrdinalIgnoreCase) && row.Author.Length > 0
                    : row.Author.Equals(v, StringComparison.OrdinalIgnoreCase));
            case "is":
                return Is(v.ToLowerInvariant() switch
                {
                    "unread" => row.Unread,
                    "new" => row.IsNew,
                    "draft" => row.IsDraft,
                    "mine" => row.Source == InboxRowSource.Mine || (row.Author.Length > 0 && row.Author.Equals(context.Viewer, StringComparison.OrdinalIgnoreCase)),
                    "requested" => row.Source == InboxRowSource.Requested,
                    "watched" => row.Source == InboxRowSource.Watched,
                    "local" => row.Source == InboxRowSource.Local,
                    "stale" => row.Progress is { Analysed: true, OutOfDate: true },
                    "bot" => row.IsBot,
                    _ => false,
                });
            case "review":
                return Is(v.ToLowerInvariant() switch
                {
                    "awaiting" => row.Review == InboxReviewState.Awaiting,
                    "approved" => row.Review == InboxReviewState.Approved,
                    "changes" => row.Review == InboxReviewState.ChangesRequested,
                    "none" => row.Review is null or InboxReviewState.None,
                    _ => false,
                });
            case "checks":
                return Is(v.ToLowerInvariant() switch
                {
                    "failing" => row.Checks == InboxCheckState.Failure,
                    "pending" => row.Checks == InboxCheckState.Pending,
                    "passing" => row.Checks == InboxCheckState.Success,
                    "none" => row.Checks == InboxCheckState.None,
                    _ => false,
                });
            case "changed":
                return Is(Compare(v, row.ChangedLines));
            case "toread":
                return !row.Analysed ? QueryMatch.Unknown : Is(Compare(v, row.Progress.ToReadLines));
            case "touches":
                if (!row.Analysed)
                {
                    return QueryMatch.Unknown;
                }

                string needle = v.Replace('\\', '/');
                return Is(row.Progress.Paths.Any(p => p.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    || row.Progress.Slices.Any(s => s.Title.Contains(v, StringComparison.OrdinalIgnoreCase)));
            case "flags":
                if (!row.Analysed)
                {
                    return QueryMatch.Unknown;
                }

                return Is(v.Length == 0 || v.Equals("any", StringComparison.OrdinalIgnoreCase)
                    ? row.Progress.Flags.Count > 0
                    : row.Progress.Flags.Any(f => FlagName(f.Kind).Equals(v, StringComparison.OrdinalIgnoreCase)
                        || FlagViewModel.Label(f.Kind).Contains(v, StringComparison.OrdinalIgnoreCase)));
            case "updated":
                return Is(Within(v, context.Now - row.Updated));
            default:
                return QueryMatch.No;
        }
    }

    /// <summary>FlagKind.RawSql → "raw-sql".</summary>
    public static string FlagName(FlagKind kind)
    {
        string name = kind.ToString();
        StringBuilder text = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]))
            {
                text.Append('-');
            }

            text.Append(char.ToLowerInvariant(name[i]));
        }

        return text.ToString();
    }

    /// <summary>"&lt;200", "&gt;=50", "100", "100..500" against a number. Anything unreadable matches nothing.</summary>
    public static bool Compare(string spec, int value)
    {
        string[] range = spec.Split("..", 2);
        if (range.Length == 2)
        {
            return int.TryParse(range[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lo)
                && int.TryParse(range[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hi)
                && value >= lo && value <= hi;
        }

        (string op, string rest) = spec.StartsWith("<=", StringComparison.Ordinal) ? ("<=", spec[2..])
            : spec.StartsWith(">=", StringComparison.Ordinal) ? (">=", spec[2..])
            : spec.StartsWith('<') ? ("<", spec[1..])
            : spec.StartsWith('>') ? (">", spec[1..])
            : ("=", spec);
        if (!int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
        {
            return false;
        }

        return op switch
        {
            "<" => value < n,
            "<=" => value <= n,
            ">" => value > n,
            ">=" => value >= n,
            _ => value == n,
        };
    }

    /// <summary>"&lt;7d" (within a week), "&gt;30d" (older than a month); units m, h, d, w. No operator means within.</summary>
    public static bool Within(string spec, TimeSpan age)
    {
        bool older = spec.StartsWith('>');
        string body = spec.TrimStart('<', '>', '=');
        if (body.Length < 2 || !double.TryParse(body[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double n))
        {
            return false;
        }

        TimeSpan? span = char.ToLowerInvariant(body[^1]) switch
        {
            'm' => TimeSpan.FromMinutes(n),
            'h' => TimeSpan.FromHours(n),
            'd' => TimeSpan.FromDays(n),
            'w' => TimeSpan.FromDays(n * 7),
            _ => null,
        };
        return span is { } s && (older ? age > s : age <= s);
    }

    // ------------------------------------------------------------------ explanation

    /// <summary>Why a matching row matched, in words: "title “contact”, repo shop, checks pending".</summary>
    public string Explain(InboxRow row, QueryContext context) => string.Join(", ", Terms
        .Where(t => !t.IsEmpty && Match(t, row, context) == QueryMatch.Yes)
        .Select(t => t.IsText ? (t.Negated ? $"not “{t.Values[0]}”" : $"“{t.Values[0]}”") : t.ToString()));

    /// <summary>The terms a row can't be judged on yet, e.g. "toread:<200".</summary>
    public IEnumerable<QueryTerm> UnknownTerms(InboxRow row, QueryContext context) => Terms.Where(t => Match(t, row, context) == QueryMatch.Unknown);

    /// <summary>The title cut into plain and matched parts for the free-text words.</summary>
    public static IReadOnlyList<(string Text, bool Match)> Highlight(string title, IEnumerable<string> words)
    {
        bool[] marks = new bool[title.Length];
        foreach (string word in words.Where(w => w.Length > 0))
        {
            for (int at = title.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = title.IndexOf(word, at + word.Length, StringComparison.OrdinalIgnoreCase))
            {
                Array.Fill(marks, true, at, word.Length);
            }
        }

        List<(string, bool)> parts = new List<(string, bool)>();
        int start = 0;
        for (int i = 1; i <= title.Length; i++)
        {
            if (i == title.Length || marks[i] != marks[start])
            {
                parts.Add((title[start..i], marks[start]));
                start = i;
            }
        }

        return parts;
    }

    // ------------------------------------------------------------------ suggestions

    /// <summary>
    /// Suggestions for the last word of <paramref name="text"/>, evaluated within the rest of the query: keys while the
    /// word has no colon, then the values that exist in the rows the rest leaves, each with the count it would leave.
    /// </summary>
    public static IReadOnlyList<QuerySuggestion> Suggest(string committed, string text, IReadOnlyList<InboxRow> rows, QueryContext context)
    {
        List<string> words = Tokens(text).ToList();
        string partial = text.Length == 0 || char.IsWhiteSpace(text[^1]) ? "" : words.LastOrDefault() ?? "";
        InboxQuery rest = Parse($"{committed} {string.Join(' ', partial.Length == 0 ? words : words.SkipLast(1))}");
        bool negated = partial.StartsWith('-');
        string body = negated ? partial[1..] : partial;
        int colon = body.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !IsKey(body[..colon]))
        {
            IEnumerable<QuerySuggestion> keys = KeyHelp.Where(k => k.Key.StartsWith(body, StringComparison.OrdinalIgnoreCase))
                .Select(k => new QuerySuggestion($"{(negated ? "-" : "")}{k.Key}:", k.Key + ":", k.Detail, null, IsKey: true));
            if (body.Length < 2)
            {
                return [.. keys];
            }

            // "fail" also offers checks:failing: values whose name starts with the word, across the fixed lists.
            IEnumerable<QuerySuggestion> direct = new[] { ("is", IsValues), ("review", ReviewValues), ("checks", CheckValues) }
                .SelectMany(k => k.Item2.Where(v => v.StartsWith(body, StringComparison.OrdinalIgnoreCase)).Select(v => (k.Item1, v)))
                .Select(kv => ValueSuggestion(rest, new QueryTerm(kv.Item1, [], negated), kv.v, rows, context, ""));
            return [.. keys, .. direct.Where(s => s.Count > 0)];
        }

        string key = body[..colon].ToLowerInvariant();
        string[] typed = body[(colon + 1)..].Split(',');
        List<string> chosen = typed[..^1].Where(v => v.Length > 0).ToList();
        string last = typed[^1];
        QueryTerm term = new QueryTerm(key, chosen, negated);
        List<InboxRow> within = rows.Where(r => rest.Match(r, context) == QueryMatch.Yes).ToList();
        return [.. Candidates(key, within, context)
            .Where(c => !chosen.Contains(c.Value, StringComparer.OrdinalIgnoreCase)
                && (last.Length == 0 || c.Value.Contains(last, StringComparison.OrdinalIgnoreCase)))
            .Where(c => key is "toread" or "changed" or "updated" or "touches"
                || within.Any(r => Match(new QueryTerm(key, [c.Value], negated), r, context) == QueryMatch.Yes))
            .Select(c => ValueSuggestion(rest, term, c.Value, rows, context, c.Detail))
            .Take(12)];
    }

    private static QuerySuggestion ValueSuggestion(InboxQuery rest, QueryTerm term, string value, IReadOnlyList<InboxRow> rows, QueryContext context, string detail)
    {
        QueryTerm with = term with { Values = [.. term.Values, value] };
        InboxQuery query = rest.With(with);
        int count = rows.Count(r => query.Match(r, context) == QueryMatch.Yes);
        return new QuerySuggestion(with.ToString(), value, detail, count, IsKey: false);
    }

    /// <summary>The values worth offering for a key, from the rows in view.</summary>
    public static IEnumerable<(string Value, string Detail)> Candidates(string key, IReadOnlyList<InboxRow> rows, QueryContext context) => key switch
    {
        "repo" => rows.Where(r => r.Source != InboxRowSource.Local).GroupBy(r => r.Repository, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, "")),
        "author" => new[] { ("me", context.Viewer) }.Concat(rows.Where(r => r.Author.Length > 0).GroupBy(r => r.Author, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, ""))),
        "is" => IsValues.Select(v => (v, "")),
        "review" => ReviewValues.Select(v => (v, v switch { "changes" => "changes requested", "none" => "no review needed", _ => "" })),
        "checks" => CheckValues.Select(v => (v, v switch
        {
            "failing" => "✕ one or more failed",
            "pending" => "● still running",
            "passing" => "✓ all passed",
            _ => "no checks configured",
        })),
        "flags" => new[] { ("any", "at least one red flag") }.Concat(rows.SelectMany(r => r.Progress.Flags).Select(f => f.Kind).Distinct()
            .Select(k => (FlagName(k), FlagViewModel.Label(k)))),
        "toread" or "changed" => [("<100", "small"), ("<500", ""), (">1000", ""), (">5000", "large")],
        "updated" => [("<1d", "today"), ("<7d", "this week"), (">30d", "older than a month")],
        "touches" => rows.SelectMany(r => r.Progress.Slices.Select(s => s.Title)).Distinct(StringComparer.OrdinalIgnoreCase).Take(20).Select(t => (t, "slice")),
        _ => [],
    };

    /// <summary>For an empty result: each term with the number of rows dropping it alone would bring back.</summary>
    public IReadOnlyList<(QueryTerm Term, int Count)> Relaxations(IReadOnlyList<InboxRow> rows, QueryContext context) =>
        [.. Terms.Where(t => !t.IsEmpty).Select(t => (t, rows.Count(r => Without(t).Match(r, context) == QueryMatch.Yes))).Where(x => x.Item2 > 0)];

    // ------------------------------------------------------------------ tokens

    /// <summary>Space-separated words; a double-quoted run is one word.</summary>
    public static IEnumerable<string> Tokens(string text)
    {
        StringBuilder word = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
                word.Append(c);
            }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (word.Length > 0)
                {
                    yield return word.ToString();
                    word.Clear();
                }
            }
            else
            {
                word.Append(c);
            }
        }

        if (word.Length > 0)
        {
            yield return word.ToString();
        }
    }

    private static List<string> SplitValues(string text)
    {
        List<string> values = new List<string>();
        StringBuilder word = new StringBuilder();
        bool quoted = false;
        foreach (char c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (c == ',' && !quoted)
            {
                if (word.Length > 0)
                {
                    values.Add(word.ToString());
                }

                word.Clear();
            }
            else
            {
                word.Append(c);
            }
        }

        if (word.Length > 0)
        {
            values.Add(word.ToString());
        }

        return values;
    }

    private static string Unquote(string text) => text.Length >= 2 && text[0] == '"' && text[^1] == '"' ? text[1..^1] : text.Trim('"');
}
