namespace Lumen.App.ViewModels;

/// <summary>What a query is evaluated against besides the row: who "me" is and what "now" is.</summary>
public sealed record QueryContext(string Viewer, DateTimeOffset Now);
