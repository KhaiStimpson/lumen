namespace Lumen.App.ViewModels;

/// <summary>
/// A label is a bold prefix at the start of the comment ("**Must fix:** the callers…"): plain Markdown, so GitHub shows
/// it and nothing else has to store it.
/// </summary>
public static class ReviewLabels
{
    public static IReadOnlyList<ReviewLabel> All { get; } = [ReviewLabel.Nit, ReviewLabel.Question, ReviewLabel.MustFix];

    public static string Text(ReviewLabel label) => label switch
    {
        ReviewLabel.Nit => "Nit",
        ReviewLabel.Question => "Question",
        ReviewLabel.MustFix => "Must fix",
        _ => "",
    };

    private static string Prefix(ReviewLabel label) => $"**{Text(label)}:** ";

    /// <summary>The label a comment starts with, and the rest of it.</summary>
    public static (ReviewLabel Label, string Remainder) Read(string? body)
    {
        body ??= "";
        foreach (ReviewLabel label in All)
        {
            string prefix = Prefix(label);
            if (body.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return (label, body[prefix.Length..]);
            }

            // Typed by hand without the space, or the whole body is just the label.
            if (body.TrimEnd().Equals(prefix.TrimEnd(), StringComparison.OrdinalIgnoreCase))
            {
                return (label, "");
            }
        }

        return (ReviewLabel.None, body);
    }

    /// <summary>The comment with <paramref name="label"/> in place of whatever label it had; None takes it off.</summary>
    public static string With(string? body, ReviewLabel label)
    {
        string rest = Read(body).Remainder;
        return label == ReviewLabel.None ? rest : Prefix(label) + rest;
    }
}
