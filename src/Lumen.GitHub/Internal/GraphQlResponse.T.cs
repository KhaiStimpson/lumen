namespace Lumen.GitHub.Internal;

internal sealed record GraphQlResponse<TData>(TData? Data, List<GraphQlErrorDto>? Errors);
