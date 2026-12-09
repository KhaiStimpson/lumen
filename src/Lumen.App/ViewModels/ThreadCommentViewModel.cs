using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class ThreadCommentViewModel(ThreadComment comment, DateTimeOffset now, string? suggestionBase)
{
    public ThreadComment Model { get; } = comment;

    public string Author => Model.Author;

    public string Initial => Model.Author.Length == 0 ? "?" : Model.Author[..1].ToUpperInvariant();

    public string Body => Model.Body;

    public string AgeLabel => InboxItemViewModel.Age(Model.CreatedAt?.ToDateTimeOffset() ?? now, now);

    public bool IsPending => Model.IsPending;

    /// <summary>The lines a suggestion replaces, so it reads as a mini diff.</summary>
    public string? SuggestionBase { get; } = suggestionBase;

    public string Url => Model.Url;
}
