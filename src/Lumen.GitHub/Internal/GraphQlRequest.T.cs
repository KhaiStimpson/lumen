namespace Lumen.GitHub.Internal;

internal sealed record GraphQlRequest<TVariables>(string Query, TVariables Variables);
