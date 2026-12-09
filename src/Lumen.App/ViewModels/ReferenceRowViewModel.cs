using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One result: where it is, the line with the name emphasised, what kind of use it is and the member around it.</summary>
public sealed partial class ReferenceRowViewModel : ObservableObject
{
    public ReferenceRowViewModel(SymbolUsage usage)
    {
        Usage = usage;
        SymbolLocation location = usage.Location ?? new SymbolLocation();
        Location = location;
        KindLabel = UsageLabels.For(usage);
        Enclosing = usage.Enclosing;
        (Before, Name, After) = Split(location.LineText, location.Column, location.Length);
        if (usage.InMetadata)
        {
            Name = location.SymbolName;
            Before = "";
            After = usage.Assembly.Length > 0 ? $"  ({usage.Assembly})" : "";
        }
    }

    public SymbolUsage Usage { get; }

    public SymbolLocation Location { get; }

    public string Path => Location.Path;

    public int Line => Location.Line;

    public string LineLabel => Line > 0 ? Line.ToString(CultureInfo.InvariantCulture) : "";

    public bool InChange => Location.InChange;

    /// <summary>The line text before the name (leading indentation removed), the name, and the rest.</summary>
    public string Before { get; }

    public string Name { get; }

    public string After { get; }

    /// <summary>"reference", "call", "renders", "posts to"…</summary>
    public string KindLabel { get; }

    public bool IsDefinition => Usage.Kind == UsageKind.Definition;

    /// <summary>The member the use sits in, or for markup the link's reason in words.</summary>
    public string Enclosing { get; }

    public bool HasEnclosing => Enclosing.Length > 0;

    /// <summary>"changed line" when this change adds or edits the line.</summary>
    public bool OnChangedLine => Location.OnChangedLine;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>What a screen reader (and the tooltip) says for the row.</summary>
    public string Description => string.Create(CultureInfo.InvariantCulture, $"{KindLabel}, line {Line}{(HasEnclosing ? $", in {Enclosing}" : "")}");

    private static (string Before, string Name, string After) Split(string text, int column, int length)
    {
        int start = 0;
        while (start < text.Length && start < column && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        if (column < start || column > text.Length)
        {
            return (text.Trim(), "", "");
        }

        int end = Math.Min(text.Length, column + Math.Max(0, length));
        return (text[start..column], text[column..end], text[end..].TrimEnd());
    }
}
