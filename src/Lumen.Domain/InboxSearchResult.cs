namespace Lumen.Domain;

public sealed record InboxSearchResult(string ViewerLogin, IReadOnlyDictionary<string, IReadOnlyList<InboxItem>> Results);

