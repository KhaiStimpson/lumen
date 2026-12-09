using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// The Comments page's filter: free text over the comments, the path and the people, plus tokens:
/// <c>reviewer:priya</c>, <c>label:must</c> (Must fix, Question, Nit or Bot) and <c>file:Export</c>.
/// </summary>
public sealed record FeedbackFilter(IReadOnlyList<string> Words, IReadOnlyList<string> Reviewers, IReadOnlyList<string> Labels, IReadOnlyList<string> Files)
{
    public static readonly FeedbackFilter None = new([], [], [], []);

    public bool IsEmpty => Words.Count == 0 && Reviewers.Count == 0 && Labels.Count == 0 && Files.Count == 0;

    public static FeedbackFilter Parse(string? text)
    {
        List<string> words = [], reviewers = [], labels = [], files = [];
        foreach (string part in (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = part.IndexOf(':', StringComparison.Ordinal);
            (string key, string value) = colon > 0 ? (part[..colon].ToLowerInvariant(), part[(colon + 1)..]) : ("", part);
            switch (key)
            {
                case "reviewer" or "author" or "by" when value.Length > 0:
                    reviewers.Add(value.TrimStart('@'));
                    break;
                case "label" or "is" when value.Length > 0:
                    labels.Add(Squash(value));
                    break;
                case "file" or "path" when value.Length > 0:
                    files.Add(value);
                    break;
                default:
                    words.Add(part);
                    break;
            }
        }

        return new FeedbackFilter(words, reviewers, labels, files);
    }

    /// <summary>
    /// Every kind of token must match (within a kind, any of its values): the reviewer is whoever started the thread,
    /// the label is the first comment's, the file a part of the path. Free words match the comments, the path or anyone
    /// in the thread.
    /// </summary>
    public bool Matches(ReviewThread thread)
    {
        ThreadComment? first = thread.Comments.FirstOrDefault();
        string reviewer = first?.Author ?? "";
        string label = Squash(first is null ? "" : FeedbackRules.LabelOf(first.Body, reviewer));
        if (Reviewers.Count > 0 && !Reviewers.Any(r => reviewer.Contains(r, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (Labels.Count > 0 && (label.Length == 0 || !Labels.Any(l => label.StartsWith(l, StringComparison.Ordinal))))
        {
            return false;
        }

        if (Files.Count > 0 && !Files.Any(f => thread.Path.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return Words.All(w => thread.Path.Contains(w, StringComparison.OrdinalIgnoreCase)
                              || thread.Comments.Any(c => c.Body.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Author.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>"Must fix" and "must-fix" both read "mustfix".</summary>
    private static string Squash(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
