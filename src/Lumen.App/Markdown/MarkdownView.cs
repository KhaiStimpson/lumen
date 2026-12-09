using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Lumen.App.Diff;

namespace Lumen.App.Markdown;

/// <summary>
/// Renders Markdown with the app's typography (descriptions, conversation and review comments). Text is
/// selectable; code blocks are highlighted; a <c>```suggestion</c> block is shown as the change it proposes.
/// </summary>
public sealed class MarkdownView : UserControl
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    /// <summary>The lines a suggestion replaces, shown as removed above the suggestion.</summary>
    public static readonly StyledProperty<string?> SuggestionBaseProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(SuggestionBase));

    public static readonly StyledProperty<string?> PathProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Path));

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public string? SuggestionBase
    {
        get => GetValue(SuggestionBaseProperty);
        set => SetValue(SuggestionBaseProperty, value);
    }

    /// <summary>The file a suggestion belongs to, for syntax highlighting.</summary>
    public string? Path
    {
        get => GetValue(PathProperty);
        set => SetValue(PathProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty || change.Property == SuggestionBaseProperty || change.Property == PathProperty)
        {
            Content = Render();
        }
    }

    private StackPanel Render()
    {
        StackPanel panel = new() { Spacing = 8 };
        foreach (MarkdownBlock block in MarkdownParser.Parse(Markdown))
        {
            panel.Children.Add(block switch
            {
                HeadingBlock h => Text(h.Text, h.Level <= 2 ? "h3" : "body", FontWeight.SemiBold),
                ParagraphBlock p => Text(p.Text, "body", null),
                QuoteBlock q => new Border
                {
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    [!Border.BorderBrushProperty] = this.GetResourceObservable("Border.Strong").ToBinding(),
                    Padding = new Thickness(10, 0, 0, 0),
                    Child = Text(q.Text, "body secondary", null),
                },
                ListBlock l => List(l),
                CodeBlock { Language: "suggestion" } c => Suggestion(c.Code),
                CodeBlock c => Code(c.Code, c.Language),
                _ => new Border { Height = 1, Margin = new Thickness(0, 4), [!Border.BackgroundProperty] = this.GetResourceObservable("Border.Subtle").ToBinding() },
            });
        }

        return panel;
    }

    private SelectableTextBlock Text(string text, string classes, FontWeight? weight)
    {
        SelectableTextBlock block = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 19 };
        foreach (string cls in classes.Split(' '))
        {
            block.Classes.Add(cls);
        }

        if (weight is { } w)
        {
            block.FontWeight = w;
        }

        block.Inlines = Inlines(text);
        return block;
    }

    private InlineCollection Inlines(string text)
    {
        InlineCollection inlines = new();
        foreach ((string? content, bool bold, bool italic, bool code, string? link) in MarkdownParser.Inlines(text))
        {
            Run run = new(content);
            if (bold)
            {
                run.FontWeight = FontWeight.SemiBold;
            }

            if (italic)
            {
                run.FontStyle = FontStyle.Italic;
            }

            if (code)
            {
                run.Bind(TextElement.FontFamilyProperty, this.GetResourceObservable("CodeFont"));
                run.Bind(TextElement.BackgroundProperty, this.GetResourceObservable("Surface.Sunken"));
                run.FontSize = 11.5;
            }

            if (link is not null)
            {
                run.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("Accent"));
                run.TextDecorations = TextDecorations.Underline;
            }

            inlines.Add(run);
        }

        return inlines;
    }

    private StackPanel List(ListBlock list)
    {
        StackPanel panel = new() { Spacing = 3 };
        for (int i = 0; i < list.Items.Count; i++)
        {
            string marker = list.Checked[i] switch
            {
                true => "☑",
                false => "☐",
                _ => list.Ordered ? $"{i + 1}." : "•",
            };
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("20,*") };
            row.Children.Add(new TextBlock { Text = marker, FontSize = 12.5, Classes = { "secondary" } });
            SelectableTextBlock item = Text(list.Items[i], "body", null);
            Grid.SetColumn(item, 1);
            row.Children.Add(item);
            panel.Children.Add(row);
        }

        return panel;
    }

    private Border Code(string code, string language)
    {
        CodeSnippet snippet = new() { Code = code, Path = LanguagePath(language) ?? Path ?? "", StartLine = 1, ShowLineNumbers = false };
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(0, 6),
            [!Border.BackgroundProperty] = this.GetResourceObservable("Surface.Sunken").ToBinding(),
            Child = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = snippet },
        };
    }

    /// <summary>A suggested change reads as a small diff: the lines it replaces, then the suggestion.</summary>
    private Border Suggestion(string code)
    {
        StackPanel panel = new();
        panel.Children.Add(new TextBlock
        {
            Text = "Suggested change",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(10, 6, 10, 4),
            Classes = { "secondary" },
        });

        void Lines(string text, string background, string sign)
        {
            foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n'))
            {
                Border row = new()
                {
                    Padding = new Thickness(10, 0),
                    [!Border.BackgroundProperty] = this.GetResourceObservable(background).ToBinding(),
                    Child = new TextBlock
                    {
                        Text = $"{sign} {line}",
                        FontSize = 12,
                        [!TextBlock.FontFamilyProperty] = this.GetResourceObservable("CodeFont").ToBinding(),
                    },
                };
                panel.Children.Add(row);
            }
        }

        if (!string.IsNullOrEmpty(SuggestionBase))
        {
            Lines(SuggestionBase, "Diff.Removed.Bg", "−");
        }

        Lines(code, "Diff.Added.Bg", "+");
        return new Border
        {
            Name = "Suggestion",
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Padding = new Thickness(0, 0, 0, 6),
            [!Border.BorderBrushProperty] = this.GetResourceObservable("Border.Subtle").ToBinding(),
            [!Border.BackgroundProperty] = this.GetResourceObservable("Surface.Raised").ToBinding(),
            Child = panel,
        };
    }

    private static string? LanguagePath(string language) => language.ToLowerInvariant() switch
    {
        "" => null,
        "csharp" or "cs" or "c#" => "x.cs",
        "ts" or "typescript" => "x.ts",
        "js" or "javascript" => "x.js",
        "json" => "x.json",
        "sql" => "x.sql",
        "yaml" or "yml" => "x.yml",
        "xml" => "x.xml",
        "bash" or "sh" or "shell" => "x.sh",
        "powershell" or "ps1" => "x.ps1",
        "diff" => "x.diff",
        var other => $"x.{other}",
    };
}
