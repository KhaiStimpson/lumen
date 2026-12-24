using Lumen.ParseWorker;

namespace Lumen.Code.TypeScript;

/// <summary>
/// Every TypeScript, TSX and JSX parse of pull-request text goes through here. The parser (tree-sitter) is native code
/// that some files make hang, take gigabytes or abort, so it runs in <c>Lumen.ParseWorker</c> processes that are held to
/// a memory limit and killed when a file takes too long. Such a file is not read: null, which means no facts.
/// </summary>
internal static class TypeScriptSource
{
    /// <summary>Real code takes milliseconds, and a full-size file about a second.</summary>
    private static readonly TimeSpan MaxTime = TimeSpan.FromSeconds(3);

    // The pool is for the life of the engine; Windows ends its workers with it.
    private static readonly ParseWorkerPool Workers = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4), stop => new ParseWorkerProcess(stop), TimeProvider.System);

    public static bool IsTypeScript(string path) => GrammarFor(path) is not null;

    /// <summary>The file's tree, or null when it isn't TypeScript or JSX, or is past a limit.</summary>
    public static TypeScriptTree? Parse(string path, string text, CancellationToken cancellationToken = default) =>
        Parse(path, text, MaxTime, cancellationToken);

    /// <summary>With a limit of the caller's own, so a test can put the time limit within or out of reach.</summary>
    internal static TypeScriptTree? Parse(string path, string text, TimeSpan limit, CancellationToken cancellationToken) =>
        GrammarFor(path) is { } grammar && text.Length <= ParseLimits.MaxChars ? Workers.Parse(grammar, text, limit, cancellationToken) : null;

    // TypeScript and TSX differ where "<T>x" is a cast in one and an element in the other.
    private static ScriptGrammar? GrammarFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ts" or ".mts" or ".cts" => ScriptGrammar.TypeScript,
        ".tsx" => ScriptGrammar.Tsx,
        ".jsx" => ScriptGrammar.JavaScript,
        _ => null,
    };
}
