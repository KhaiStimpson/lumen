namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A directive line (<c>@model T</c>, <c>@inject T Name</c>, <c>@using N</c>…); <see cref="Parts"/> are its spans.</summary>
internal sealed record RazorDirective(string Keyword, int Start, int End, IReadOnlyList<(int Start, int Length)> Parts);
