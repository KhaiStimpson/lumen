namespace Lumen.Roslyn.Flags;

/// <summary>
/// Everything one detector needs beyond its file: the other changed files (a test moved to another file was not
/// deleted) and the types bound from requests.
/// </summary>
public sealed class FlagContext(IReadOnlyList<FlagFile> files)
{
    private IReadOnlySet<string>? _bound;

    public IReadOnlyList<FlagFile> Files { get; } = files;

    /// <summary>
    /// Type names bound from a request in the changed sources: <c>[BindProperty]</c> property types and page or
    /// controller handler parameter types.
    /// </summary>
    public IReadOnlySet<string> BoundTypes => _bound ??= RedFlags.BoundTypes(Files);
}
