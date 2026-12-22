using System.Collections.Concurrent;
using Lumen.Code.Slicing;
using Lumen.Code.Slicing.Links;
using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.TypeScript.Navigation;

/// <summary>
/// One side's TypeScript as navigation. A file is read when asked for, with those it imports; only a search for usages
/// needs them all, and that index is built in the background. A name whose meaning isn't written down has no answer.
/// </summary>
internal sealed class TsCode
{
    /// <summary>Files kept as names; a search through more reads them again next time.</summary>
    private const int MaxKept = 400;

    /// <summary>Types and names followed for one name; each may be a few stack frames deeper.</summary>
    private const int MaxSteps = 300;

    private readonly IReadOnlyDictionary<string, string> _texts;
    private readonly ModuleResolver _resolver;
    private readonly ModuleGraph _graph;
    private readonly ConcurrentDictionary<string, TsCodeFile?> _files = new(StringComparer.Ordinal);
    private readonly Lazy<Task<RepositoryIndex>> _index;

    /// <param name="texts">TypeScript files and what says how their imports resolve.</param>
    /// <param name="paths">Every file of the side.</param>
    public TsCode(IReadOnlyDictionary<string, string> texts, IReadOnlyList<string> paths)
    {
        _texts = texts;
        _resolver = new ModuleResolver(paths.ToHashSet(StringComparer.Ordinal), texts.Where(t => ModuleResolver.IsConfig(t.Key)).ToDictionary(StringComparer.Ordinal));
        _graph = new ModuleGraph(p => File(p)?.Module, _resolver);
        _index = new Lazy<Task<RepositoryIndex>>(() => Task.Run(() =>
        {
            HashSet<string> others = [.. paths.Where(p => !RepositoryIndex.IsIndexed(p) || TypeScriptSource.IsTypeScript(p))];
            return RepositoryIndex.Build(texts.Concat(others.Where(p => !texts.ContainsKey(p)).Select(p => KeyValuePair.Create(p, ""))));
        }));
    }

    /// <summary>What a side reads for this: TypeScript, and the files that say where imports lead.</summary>
    public static bool Reads(string path) => RepositoryIndex.IsIndexed(path) && (TypeScriptSource.IsTypeScript(path) || ModuleResolver.IsConfig(path));

    public bool Has(string path) => _texts.ContainsKey(path) && TypeScriptSource.IsTypeScript(path);

    public string? TextOf(string path) => _texts.GetValueOrDefault(path);

    public string? Resolve(string from, string specifier) => _resolver.Resolve(from, specifier);

    /// <summary>Every file's imports and requests: built once, by the first that needs them.</summary>
    public Task<RepositoryIndex> IndexAsync(CancellationToken cancellationToken) => _index.Value.WaitAsync(cancellationToken);

    /// <summary>The file's names, or null when it isn't TypeScript of this side or can't be read.</summary>
    public TsCodeFile? File(string path, CancellationToken cancellationToken = default)
    {
        if (!Has(path))
        {
            return null;
        }

        if (_files.TryGetValue(path, out TsCodeFile? known))
        {
            return known;
        }

        TsCodeFile? file = Read(path, cancellationToken);
        if (_files.Count >= MaxKept)
        {
            _files.Clear();
        }

        // The first reading stays, so a symbol is compared with others of the same one.
        return _files.GetOrAdd(path, file);
    }

    private TsCodeFile? Read(string path, CancellationToken cancellationToken) =>
        TypeScriptSource.Parse(path, _texts[path], cancellationToken) is { } tree ? TsCodeReader.Read(path, tree) : null;

    /// <summary>What a name stands for, or null when that isn't written in this repository.</summary>
    public TsTarget? TargetOf(TsCodeFile file, TsName name) => TargetOf(file, name, new Asking());

    /// <summary>What a symbol stands for: itself, or for an import what it brings in.</summary>
    public TsTarget? TargetOf(TsCodeFile file, TsSymbol symbol) =>
        symbol.Import is { } import ? Imported(file, import, isType: false)
        : symbol.Word == "import" ? null
        : new TsTarget(file.Path, symbol);

    private TsTarget? TargetOf(TsCodeFile file, TsName name, Asking asking)
    {
        if (name.Answer is { } known)
        {
            return known.Target;
        }

        if (!asking.Step())
        {
            return null;
        }

        TsTarget? target = name.Module is { } module ? Imported(file, module, name.IsType)
            : name.Symbol is { } symbol ? symbol.Import is { } import ? Imported(file, import, name.IsType) : TargetOf(file, symbol)
            : name.Owner is { } owner ? name.IsProp ? Prop(file, owner, TextOf(file, name), asking) : Member(file, owner, TextOf(file, name), asking)
            : null;

        // Given up on is not an answer to keep: asked by itself, it may have one.
        if (target is not null || !asking.IsOver)
        {
            name.Answer = new TsAnswer(target);
        }

        return target;
    }

    private TsTarget? Imported(TsCodeFile file, TsModuleName module, bool isType) =>
        _resolver.Resolve(file.Path, module.Specifier) is { } path ? Exported(path, module.Name, isType)
        : IsPackage(module.Specifier) ? new TsTarget("", null, module.Specifier, module.Name)
        : null;

    /// <summary>An import of this repository that leads nowhere isn't a package's.</summary>
    private static bool IsPackage(string specifier) => specifier.Length > 0 && (char.IsAsciiLetter(specifier[0]) || (specifier[0] == '@' && specifier.Length > 1 && specifier[1] != '/'));

    private TsTarget? Exported(string path, string name, bool isType)
    {
        // A stylesheet, an image, plain JavaScript: the file is as far as this goes.
        if (name == "*" || !Has(path))
        {
            return new TsTarget(path, null);
        }

        return _graph.Origin(path, name) is not { } origin ? null
            : origin.Name == "*" ? new TsTarget(origin.Path, null)
            : File(origin.Path)?.TopLevel(origin.Name, isType) is { Word: not "import" } symbol ? new TsTarget(origin.Path, symbol)
            : !Has(origin.Path) ? new TsTarget(origin.Path, null)
            : null;
    }

    private TsTarget? Member(TsCodeFile file, TsShape owner, string name, Asking asking)
    {
        if (owner.Symbol >= 0 && MemberOf(new TsTarget(file.Path, file.Symbols[owner.Symbol]), file, name, asking) is { } own)
        {
            return own;
        }

        foreach (int start in owner.Names)
        {
            foreach (TsName from in file.NamesFrom(start))
            {
                if (TargetOf(file, from, asking) is { } target && File(target.Path) is { } there && MemberOf(target, there, name, asking) is { } found)
                {
                    return found;
                }
            }
        }

        return null;
    }

    private TsTarget? MemberOf(TsTarget target, TsCodeFile there, string name, Asking asking)
    {
        if (!asking.Step())
        {
            return null;
        }

        if (target.Symbol is not { } symbol)
        {
            // import * as api from './api'
            return Exported(target.Path, name, isType: false);
        }

        if (symbol.Members.TryGetValue(name, out TsSymbol? member))
        {
            return new TsTarget(there.Path, member);
        }

        // An alias of an object type and more is its own holder of members.
        return symbol.Shape is { } shape ? Member(there, shape.Symbol == symbol.Id ? shape with { Symbol = -1 } : shape, name, asking) : null;
    }

    private TsTarget? Prop(TsCodeFile file, TsShape component, string name, Asking asking)
    {
        foreach (TsName from in component.Names.SelectMany(file.NamesFrom))
        {
            if (TargetOf(file, from, asking) is { Symbol.Props: { } props } target && File(target.Path) is { } there)
            {
                return Member(there, props, name, asking);
            }
        }

        return null;
    }

    /// <summary>
    /// One question's work. Types that extend each other in circles, or each two that extend two more, never end or double
    /// at every step; real code takes a few steps.
    /// </summary>
    private sealed class Asking
    {
        private int _steps = MaxSteps;

        public bool IsOver => _steps <= 0;

        public bool Step() => _steps-- > 0;
    }

    private static string TextOf(TsCodeFile file, TsName name) => file.Text.Substring(name.Start, name.Length);

    /// <summary>
    /// The files that may use <paramref name="target"/>. A member can be reached through any value, so every file that
    /// has its name is read; a top-level name is only used where it, or a file that passes it on, is imported.
    /// </summary>
    public async Task<IReadOnlyList<string>> CandidatesAsync(TsTarget target, CancellationToken cancellationToken)
    {
        if (target.Symbol is { IsTopLevel: false, Container: < 0 } or { Kind: Symbols.CodeSymbolKind.Constructor })
        {
            return [target.Path];
        }

        if (target.Symbol is { IsTopLevel: false } member)
        {
            return [.. _texts.Where(t => TypeScriptSource.IsTypeScript(t.Key) && t.Value.Contains(member.Name, StringComparison.Ordinal)).Select(t => t.Key).Order(StringComparer.Ordinal)];
        }

        RepositoryIndex index = await IndexAsync(cancellationToken).ConfigureAwait(false);
        ModuleGraph graph = new(p => index.TypeScript.GetValueOrDefault(p)?.Module, _resolver);
        Dictionary<(string Path, string Name), bool> asked = [];
        List<string> found = target.Path.Length > 0 && Has(target.Path) ? [target.Path] : [];
        foreach (TypeScriptFile file in index.TypeScript.Values.Where(f => f.Path != target.Path).OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IEnumerable<(string Specifier, string Name)> named = file.Module.Imports.SelectMany(i => i.Names.Select(n => (i.Specifier, n.Name)).DefaultIfEmpty((i.Specifier, "*")))
                .Concat(file.Module.Exports.Where(e => e.Specifier is not null).Select(e => (e.Specifier!, e.Source ?? "*")));
            if (named.Any(n => Reaches(file.Path, n.Specifier, n.Name)))
            {
                found.Add(file.Path);
            }
        }

        return found;

        bool Reaches(string from, string specifier, string name)
        {
            if (target.Package is { } package)
            {
                return specifier == package && name == target.Name && _resolver.Resolve(from, specifier, cancellationToken) is null;
            }

            if (_resolver.Resolve(from, specifier, cancellationToken) is not { } path)
            {
                return false;
            }

            if (!asked.TryGetValue((path, name), out bool reaches))
            {
                // Through "* as api" any of its exports may be meant, one that is only passed on too.
                string? wanted = target.Symbol?.Name;
                asked[(path, name)] = reaches = path == target.Path && (wanted is null || name == "*")
                    || (wanted is not null && (name == "*" ? Passes(path) : graph.Origin(path, name)?.Path == target.Path));
            }

            return reaches;
        }

        bool Passes(string path) => index.TypeScript.TryGetValue(path, out TypeScriptFile? file)
            && file.Module.Exports.Any(e => e.Name == "*" ? _resolver.Resolve(path, e.Specifier!, cancellationToken) is not null : graph.Origin(path, e.Name)?.Path == target.Path);
    }

    /// <summary>Every name of a file that stands for <paramref name="target"/>.</summary>
    public IEnumerable<(TsCodeFile File, TsName Name)> UsesIn(string path, TsTarget target, CancellationToken cancellationToken)
    {
        if (File(path, cancellationToken) is not { } file)
        {
            yield break;
        }

        foreach (TsName name in file.Names.Where(n => n.Use != TsNameUse.Closing))
        {
            if (TargetOf(file, name) is { } meant && IsSame(meant, target))
            {
                yield return (file, name);
            }
        }
    }

    /// <summary>By place, not by object: a file that was dropped and read again has new symbols.</summary>
    private static bool IsSame(TsTarget one, TsTarget other) =>
        one.Path == other.Path && one.Package == other.Package && one.Name == other.Name && one.Symbol?.Id == other.Symbol?.Id;

    /// <summary>The requests of a file that go to one C# endpoint for certain, by line.</summary>
    public async Task<IReadOnlyList<TsRequest>> RequestsAsync(ApiEndpoints endpoints, string? path, CancellationToken cancellationToken)
    {
        RepositoryIndex index = await IndexAsync(cancellationToken).ConfigureAwait(false);
        ScriptRequests requests = new(index.Modules);
        List<TsRequest> found = [];
        foreach (TypeScriptFile file in path is null ? index.TypeScript.Values : index.TypeScript.TryGetValue(path, out TypeScriptFile? one) ? [one] : [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            found.AddRange(file.Declarations.SelectMany(d => requests.Of(file.Path, d)).Distinct()
                .Select(r => (Request: r, endpoints.Find(r).Certain)).Where(r => r.Certain is not null).Select(r => new TsRequest(file.Path, r.Request, r.Certain!)));
        }

        return found;
    }

    /// <summary>
    /// Where a request is written: the call on its line, and the text of its address when it has one there. Several calls
    /// on a line are told apart by that text; otherwise there is no telling.
    /// </summary>
    public static TsCallSite? SiteOf(TsCodeFile file, ScriptRequest request)
    {
        List<TsCallSite> calls = [.. file.Calls.Where(c => c.Line == request.Line)];
        List<TsCallSite> written = [.. calls.Where(c => c.UrlStart >= 0 && IsAddress(file.Text.Substring(c.UrlStart, c.UrlLength), request.Path))];
        return written is [var only] ? only : written.Count == 0 && calls is [var single] ? single with { UrlStart = -1 } : null;
    }

    private static bool IsAddress(string text, string path)
    {
        string? last = path.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(s => !s.Contains('*', StringComparison.Ordinal));
        return last is not null && text.Contains(last, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed record TsRequest(string Path, ScriptRequest Request, ApiEndpoint Endpoint);
