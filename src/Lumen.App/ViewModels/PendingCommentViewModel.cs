using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed partial class PendingCommentViewModel(PendingComment comment) : ObservableObject
{
    public PendingComment Model { get; } = comment;

    public string Id => Model.Id;

    public string Path => Model.Path;

    public string FileName => System.IO.Path.GetFileName(Model.Path);

    public LineSide Side => Model.Side == Contracts.DiffSide.Left ? LineSide.Left : LineSide.Right;

    public int Line => Model.Line;

    public string LocationLabel => (Model.StartLine > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{FileName}:{Model.StartLine}–{Model.Line}")
            : string.Create(CultureInfo.InvariantCulture, $"{FileName}:{Model.Line}"))
        + (Model.IsReply ? " · reply" : "");

    public string Body => Model.Body;

    /// <summary>Nit, Question or Must fix, read from the start of the comment.</summary>
    public ReviewLabel Label => ReviewLabels.Read(Model.Body).Label;

    public string LabelText => ReviewLabels.Text(Label);

    public bool HasLabel => Label != ReviewLabel.None;

    public bool IsMustFix => Label == ReviewLabel.MustFix;

    public bool IsQuestion => Label == ReviewLabel.Question;

    public bool IsNit => Label == ReviewLabel.Nit;

    /// <summary>The comment without its label, which the pill already shows.</summary>
    public string Text => ReviewLabels.Read(Model.Body).Remainder;

    /// <summary>The comment as plain text (no Markdown syntax), for previews too small to render it.</summary>
    public string Preview => MarkdownText.Plain(Text);

    /// <summary>The first line of the comment, as plain text, for one-line lists.</summary>
    public string Headline => Preview.Split('\n', 2)[0].Trim() is { Length: > 0 } first ? first : LocationLabel;

    /// <summary>The code line it is on ("+ var payload = …"), when that file's diff is loaded; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuote), nameof(IsAddedQuote))]
    public partial string Quote { get; set; } = "";

    public bool HasQuote => Quote.Length > 0;

    public bool IsAddedQuote => Quote.StartsWith('+');

    /// <summary>The caret is in the member (or on the line) it is on.</summary>
    [ObservableProperty]
    public partial bool IsAtCaret { get; set; }

    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string EditBody { get; set; } = comment.Body;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }
}
