namespace Lumen.Code.Slicing;

/// <summary>Something a TypeScript file declares at its top level, or a member of such an object or class.</summary>
/// <param name="Name">"useOrders", "orderApi.list"; "default" for an unnamed default export; "" for loose statements.</param>
internal sealed record ScriptDeclaration(string Name, int StartLine, int EndLine)
{
    /// <summary>Imported and top-level names it uses, with the members read from them: "orderApi.list".</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>Calls that may be, or may wrap, a request.</summary>
    public IReadOnlyList<ScriptCall> Calls { get; init; } = [];

    /// <summary>Modules it loads with <c>import()</c>.</summary>
    public IReadOnlyList<string> LoadedModules { get; init; } = [];

    /// <summary>A function's parameters in order; one that isn't a plain name is "".</summary>
    public IReadOnlyList<string> Parameters { get; init; } = [];

    /// <summary>Its value, when that is text: a constant that URLs are built from.</summary>
    public IReadOnlyList<UrlPart>? Value { get; init; }

    /// <summary>For <c>axios.create({ baseURL })</c>: what its URLs start with; empty when it sets none.</summary>
    public IReadOnlyList<UrlPart>? ClientBase { get; init; }

    /// <summary>For <c>new OrderApi()</c>: the class, whose members it has.</summary>
    public string? InstanceOf { get; init; }

    /// <summary>Its members, which are declarations of their own.</summary>
    public IReadOnlyList<string> Members { get; init; } = [];
}
