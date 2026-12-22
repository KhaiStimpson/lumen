namespace Lumen.Code.Slicing;

/// <summary>A call written in TypeScript: <c>fetch(url, { method })</c>, <c>api.get('/orders')</c>, <c>request(path, init)</c>.</summary>
internal sealed record ScriptCall(string Callee, IReadOnlyList<ScriptArgument> Arguments, int Line, int End);

/// <param name="Url">The argument as text, or an options object's <c>url</c>; null when it is neither.</param>
/// <param name="Method">What an options object says about the HTTP method.</param>
internal sealed record ScriptArgument(IReadOnlyList<UrlPart>? Url, MethodSource Method);

/// <summary>A piece of a URL.</summary>
/// <param name="Text">The literal text, or for a name the dotted name.</param>
internal readonly record struct UrlPart(UrlPartKind Kind, string Text = "");

internal enum UrlPartKind
{
    Literal,

    /// <summary>A name whose value may be known: a constant, a parameter.</summary>
    Name,

    /// <summary>A query string chosen at run time: the path ends before it.</summary>
    Query,

    /// <summary>A value only running it would tell.</summary>
    Unknown,
}

/// <summary>Where a request's HTTP method comes from.</summary>
/// <param name="Text">The method, or the name of what holds it.</param>
internal readonly record struct MethodSource(MethodSourceKind Kind, string Text = "")
{
    public static MethodSource Get { get; } = new(MethodSourceKind.Literal, "GET");

    public static MethodSource Unknown { get; } = new(MethodSourceKind.Unknown);
}

internal enum MethodSourceKind
{
    Unknown,
    Literal,

    /// <summary>A variable or parameter that is the method.</summary>
    Name,

    /// <summary>A variable or parameter that is the options object.</summary>
    Options,
}
