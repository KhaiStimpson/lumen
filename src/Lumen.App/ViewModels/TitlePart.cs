namespace Lumen.App.ViewModels;

/// <summary>A piece of a title: matched words are marked.</summary>
public sealed record TitlePart(string Text, bool IsMatch);
