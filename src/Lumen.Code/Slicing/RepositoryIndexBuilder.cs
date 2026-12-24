using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Modules;
using Lumen.ParseWorker;

namespace Lumen.Code.Slicing;

/// <summary>
/// Parses a repository into a <see cref="RepositoryIndex"/> a part at a time, so that only the part being parsed needs
/// its texts in memory. The parts together are the same index as all of the files at once.
/// </summary>
public sealed class RepositoryIndexBuilder(ParsedFileCache? cache)
{
    /// <summary>
    /// TypeScript files that couldn't be read before the rest are left unread too: each can take seconds to give up on.
    /// </summary>
    private const int MaxUnread = 20;

    private readonly Dictionary<string, CSharpFile> _csharp = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RazorFile> _razor = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ScriptFile> _scripts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WebFormsFile> _webForms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StyleFile> _styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BuildConfigFile> _buildConfigs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeScriptFile> _typeScript = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _moduleConfigs = new(StringComparer.Ordinal);
    private readonly HashSet<string> _all = new(StringComparer.Ordinal);
    private int _unread;

    /// <summary>Parses more files, in parallel; one that can't be read is left out.</summary>
    public void Add(IEnumerable<KeyValuePair<string, string>> files, CancellationToken cancellationToken)
    {
        List<(string Path, string Text)> toParse = new();
        foreach ((string rawPath, string text) in files)
        {
            string path = rawPath.Replace('\\', '/');
            _all.Add(path);

            // Known to exist (a script tag can point at it), but not read for links: outside the indexed kinds,
            // minified, or too big to be hand-written (generated code, bundles).
            if (RepositoryIndex.IsIndexed(path) && text.Length <= RepositoryIndex.MaxIndexedChars)
            {
                if (ModuleResolver.IsConfig(path))
                {
                    _moduleConfigs[path] = text;
                }

                // Navigation asks for an index without the texts of TypeScript, which it doesn't read.
                if (TypeScriptSource.IsTypeScript(path) && (text.Length == 0 || text.Length > ParseLimits.MaxChars))
                {
                    continue;
                }

                toParse.Add((path, text));
            }
        }

        // Parsed in parallel, added in the files' order so the graph (and its link order) doesn't depend on timing.
        object?[] results = new object?[toParse.Count];
        Parallel.For(0, toParse.Count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
        {
            (string path, string text) = toParse[i];
            try
            {
                bool isTypeScript = TypeScriptSource.IsTypeScript(path);
                if (!isTypeScript || Volatile.Read(ref _unread) < MaxUnread)
                {
                    results[i] = cache is null ? Parse(path, text, cancellationToken) : cache.GetOrParse(path, text, (p, t) => Parse(p, t, cancellationToken));
                }

                if (isTypeScript && results[i] is null)
                {
                    Interlocked.Increment(ref _unread);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
#pragma warning disable CA1031 // Parsing arbitrary repository files: whatever one file throws, the others still index.
            catch (Exception)
#pragma warning restore CA1031
            {
                // An unreadable file simply has no links.
            }
        });

        for (int i = 0; i < toParse.Count; i++)
        {
            string path = toParse[i].Path;
            switch (results[i])
            {
                case CSharpFile cs:
                    _csharp[path] = cs;
                    break;
                case RazorFile view:
                    _razor[path] = view;
                    break;
                case ScriptFile script:
                    _scripts[path] = script;
                    break;
                case WebFormsFile form:
                    _webForms[path] = form;
                    break;
                case StyleFile style:
                    _styles[path] = style;
                    break;
                case TypeScriptFile file:
                    _typeScript[path] = file;
                    break;
                case BuildConfigFile config:
                    _buildConfigs[path] = config;
                    break;
            }
        }
    }

    /// <summary>The index of every file added. <paramref name="missing"/> TypeScript files had no text to give.</summary>
    public RepositoryIndex Build(int missing)
    {
        cache?.Trim();
        return new RepositoryIndex(_csharp, _razor, _scripts, _webForms, _all, _styles, _buildConfigs, _typeScript, _moduleConfigs) { UnreadTypeScript = _unread + missing };
    }

    private static object? Parse(string path, string text, CancellationToken cancellationToken) => RepositoryIndex.IsBuildConfig(path) ? MarkupReaders.ReadBuildConfig(path, text) : Path.GetExtension(path).ToLowerInvariant() switch
    {
        _ when TypeScriptSource.IsTypeScript(path) => TypeScriptSource.Parse(path, text, cancellationToken) is { } tree ? TypeScriptReader.Read(path, tree) : null,
        ".cs" => CSharpReader.Read(path, text),
        ".cshtml" => MarkupReaders.ReadRazor(path, text),
        ".js" or ".mjs" => MarkupReaders.ReadScript(path, text),
        ".aspx" or ".ascx" or ".master" => MarkupReaders.ReadWebForms(path, text),
        ".css" or ".scss" or ".sass" or ".less" => MarkupReaders.ReadStyle(path, text),
        _ => null,
    };
}
