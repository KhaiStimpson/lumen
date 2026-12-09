namespace Lumen.App.ViewModels;

/// <summary>A suggestion for the word being typed: a key ("checks:") or a value with how many rows it would leave.</summary>
public sealed record QuerySuggestion(string Insert, string Label, string Detail, int? Count, bool IsKey);
