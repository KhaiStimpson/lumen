namespace Lumen.App.Markdown;

/// <summary>A block of GitHub-flavoured Markdown, parsed into headings, paragraphs, lists, quotes and code.</summary>
public abstract record MarkdownBlock;

public sealed record HeadingBlock(int Level, string Text) : MarkdownBlock;

public sealed record ParagraphBlock(string Text) : MarkdownBlock;

public sealed record ListBlock(bool Ordered, IReadOnlyList<string> Items, IReadOnlyList<bool?> Checked) : MarkdownBlock;

public sealed record QuoteBlock(string Text) : MarkdownBlock;

/// <summary>A fenced code block; <see cref="Language"/> "suggestion" is a GitHub suggested change.</summary>
public sealed record CodeBlock(string Language, string Code) : MarkdownBlock;

public sealed record RuleBlock : MarkdownBlock;
