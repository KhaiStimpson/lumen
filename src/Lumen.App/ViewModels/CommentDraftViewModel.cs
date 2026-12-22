using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>A comment being written on a line or range of the diff. Lives until added, posted or cancelled.</summary>
public sealed partial class CommentDraftViewModel : ObservableObject
{
    public CommentDraftViewModel(string id, string path, LineSide side, int line, int? startLine, string? anchorText)
    {
        Id = id;
        Path = path;
        Side = side;
        Line = line;
        StartLine = startLine is { } s && s != line ? Math.Min(s, line) : null;
        if (StartLine is not null)
        {
            Line = Math.Max(startLine!.Value, line);
        }

        AnchorText = anchorText;
    }

    public string Id { get; }

    public string Path { get; }

    public LineSide Side { get; }

    public int Line { get; }

    public int? StartLine { get; }

    /// <summary>The selected lines' text: how a reload finds them again when they moved.</summary>
    public string? AnchorText { get; }

    /// <summary>The selected lines' text, for "Suggest change" and its preview; a removed line can't have one.</summary>
    public string? SuggestionBase => Side == LineSide.Right ? AnchorText : null;

    public string RangeLabel => (StartLine is { } start
            ? string.Create(CultureInfo.InvariantCulture, $"Lines {start}–{Line}")
            : string.Create(CultureInfo.InvariantCulture, $"Line {Line}"))
        + (Side == LineSide.Left ? " (before the change)" : "");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(IsNit), nameof(IsQuestion), nameof(IsMustFix))]
    public partial string Body { get; set; } = "";

    /// <summary>Written in the Dossier's composer rather than under its line in the diff.</summary>
    public bool IsInPane { get; set; }

    /// <summary>Nit, Question or Must fix: the bold prefix the comment starts with.</summary>
    public ReviewLabel Label => ReviewLabels.Read(Body).Label;

    public bool IsNit => Label == ReviewLabel.Nit;

    public bool IsQuestion => Label == ReviewLabel.Question;

    public bool IsMustFix => Label == ReviewLabel.MustFix;

    /// <summary>A label chip: sets that label, or takes it off when it is already set.</summary>
    [RelayCommand]
    public void SetLabel(string? name)
    {
        ReviewLabel label = Enum.TryParse<ReviewLabel>(name, ignoreCase: true, out ReviewLabel parsed) ? parsed : ReviewLabel.None;
        Body = ReviewLabels.With(Body, label == Label ? ReviewLabel.None : label);
    }

    [ObservableProperty]
    public partial bool IsPreview { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? Error { get; set; }

    public bool CanSuggest => SuggestionBase is not null;
}
