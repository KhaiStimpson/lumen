namespace Lumen.Code.Slicing.Links;

/// <summary>
/// The HTTP requests TypeScript makes, as a method and a path. <c>fetch</c> and axios are known; a function that passes
/// one of its parameters on to them (<c>request(path, init)</c>) is looked through, wherever it is declared.
/// </summary>
internal sealed class ScriptRequests(ScriptModules modules)
{
    /// <summary>Wrappers around wrappers that are followed. Real ones are two or three; each is a few stack frames.</summary>
    private const int MaxWrappers = 30;

    /// <summary>Constants made of constants that are followed.</summary>
    private const int MaxConstants = 5;

    private const int MaxRequests = 200;

    private const int MaxParts = 100;

    // A parameter in a resolved URL is "#" and its place: no name starts so.
    private const char Parameter = '#';


    private static readonly string[] Verbs = ["get", "post", "put", "delete", "patch"];

    private readonly Dictionary<(string, string), List<Raw>> _known = [];
    private readonly HashSet<(string, string)> _open = [];
    private readonly Dictionary<(string, string), List<UrlPart>> _constants = [];

    /// <summary>The requests a declaration makes itself. Those only its callers could tell the path of aren't among them.</summary>
    public IEnumerable<ScriptRequest> Of(string path, ScriptDeclaration declaration) =>
        Read(path, declaration, 0).Where(r => !IsForCaller(r)).Select(Finished).OfType<ScriptRequest>().Distinct();

    /// <summary>send(method, path): both are the caller's to say, so it is the caller's request.</summary>
    private static bool IsForCaller(Raw raw) => raw.Method.Kind is MethodSourceKind.Name or MethodSourceKind.Options && raw.Url.Exists(p => p.Kind == UrlPartKind.Name);

    private List<Raw> Read(string path, ScriptDeclaration declaration, int depth)
    {
        (string, string) key = (path, declaration.Name);
        if (_known.TryGetValue(key, out List<Raw>? known))
        {
            return known;
        }

        if (depth > MaxWrappers || !_open.Add(key))
        {
            return [];
        }

        List<Raw> found = [];
        foreach (ScriptCall call in declaration.Calls)
        {
            found.AddRange(Requests(path, declaration, call, depth));
            if (found.Count >= MaxRequests)
            {
                break;
            }
        }

        _open.Remove(key);
        return _known[key] = found;
    }

    private IEnumerable<Raw> Requests(string path, ScriptDeclaration declaration, ScriptCall call, int depth)
    {
        string[] callee = call.Callee.Split('.');
        ScriptArgument? first = call.Arguments.Count > 0 ? call.Arguments[0] : null;
        ScriptArgument? second = call.Arguments.Count > 1 ? call.Arguments[1] : null;
        string? verb = callee.Length > 1 && Verbs.Contains(callee[^1]) ? callee[^1].ToUpperInvariant() : null;
        string? package = modules.PackageOf(path, callee[0]);
        ScriptTarget? target = package is null ? modules.Target(path, call.Callee) : null;

        // fetch(url, { method }), and the same through window.
        if (target is null && package is null && call.Callee is "fetch" or "window.fetch" or "globalThis.fetch" or "self.fetch")
        {
            return Made([], second is null ? MethodSource.Get : second.Method);
        }

        if (package is not null)
        {
            return TypeScriptReader.ClientPackages.Contains(package) && callee.Length <= 2 && (callee.Length == 1 || verb is not null || callee[1] == "request") ? FromClient([]) : [];
        }

        if (target is not { } known)
        {
            // api.get('/orders') on something that isn't known, such as a client from a hook: worth a mention, no more.
            return verb is not null && first?.Url is [{ Kind: UrlPartKind.Literal, Text: ['/', ..] }, ..] ? Made([], new MethodSource(MethodSourceKind.Literal, verb)).Select(r => r with { IsGuess = true }) : [];
        }

        if (modules.Declaration(known) is not { } called)
        {
            return [];
        }

        if (called.ClientBase is { } start)
        {
            return callee.Length == 1 || verb is not null || callee[^1] == "request" ? FromClient([.. start.SelectMany(p => Resolved(known.Path, called, p, 0))]) : [];
        }

        return Wrapped(known.Path, called);

        IEnumerable<Raw> FromClient(List<UrlPart> prefix) => Made(prefix, verb is not null ? new MethodSource(MethodSourceKind.Literal, verb)
            : second is not null && first?.Method.Kind != MethodSourceKind.Literal ? second.Method
            : first?.Method.Kind is MethodSourceKind.Unknown or MethodSourceKind.Options ? MethodSource.Get
            : first?.Method ?? MethodSource.Get);

        IEnumerable<Raw> Made(List<UrlPart> prefix, MethodSource method) =>
            first?.Url is { } url ? [new Raw(prefix, [.. url.SelectMany(p => Resolved(path, declaration, p, 0)).Take(MaxParts)], InTermsOfParameters(declaration, method), call.Line, call.End)] : [];

        IEnumerable<Raw> Wrapped(string where, ScriptDeclaration wrapper)
        {
            foreach (Raw inner in Read(where, wrapper, depth + 1))
            {
                int at = inner.Url.FindIndex(p => p.Kind == UrlPartKind.Name);
                if (at >= 0 && !IsPath(inner, at, ArgumentAt(inner.Url[at].Text)?.Url))
                {
                    at = -1;
                }

                // getOrders(init) names its address and leaves the method to the caller.
                if (at < 0 && inner.Method.Kind is not (MethodSourceKind.Name or MethodSourceKind.Options))
                {
                    continue;
                }

                List<UrlPart> url = [.. inner.Url.SelectMany(p => p.Kind != UrlPartKind.Name ? [p]
                    : ArgumentAt(p.Text)?.Url is { } given ? given.SelectMany(g => Resolved(path, declaration, g, 0))
                    : [new UrlPart(UrlPartKind.Unknown)]).Take(MaxParts)];
                MethodSource method = inner.Method.Kind switch
                {
                    MethodSourceKind.Options => ArgumentAt(inner.Method.Text) is { } options ? InTermsOfParameters(declaration, options.Method) : MethodSource.Get,
                    MethodSourceKind.Name => ArgumentAt(inner.Method.Text) is not { } named ? MethodSource.Unknown
                        : named.Url is [{ Kind: UrlPartKind.Literal, Text: var text }] ? new MethodSource(MethodSourceKind.Literal, text.ToUpperInvariant())
                        : MethodSource.Unknown,
                    _ => inner.Method,
                };
                yield return new Raw(inner.Prefix, url, method, call.Line, call.End) { IsGuess = inner.IsGuess };
            }
        }

        // request(path) hands its parameter on as the path; getOrder(id) makes its own request, whoever calls it.
        static bool IsPath(Raw inner, int at, IReadOnlyList<UrlPart>? given) =>
            IsForCaller(inner) || given is [{ Kind: UrlPartKind.Literal }, ..]
            || (given is [{ Kind: UrlPartKind.Name }, ..] && !(at > 0 && inner.Url[at - 1] is { Kind: UrlPartKind.Literal, Text: [.., '/'] }));

        ScriptArgument? ArgumentAt(string parameter) =>
            parameter[0] == Parameter && int.Parse(parameter.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture) is var i && i < call.Arguments.Count ? call.Arguments[i] : null;
    }

    private static MethodSource InTermsOfParameters(ScriptDeclaration declaration, MethodSource method)
    {
        if (method.Kind is not (MethodSourceKind.Name or MethodSourceKind.Options))
        {
            return method;
        }

        int at = IndexOf(declaration, method.Text);
        return at < 0 ? MethodSource.Unknown : method with { Text = $"{Parameter}{at}" };
    }

    private static int IndexOf(ScriptDeclaration declaration, string parameter)
    {
        for (int i = 0; i < declaration.Parameters.Count; i++)
        {
            if (declaration.Parameters[i] == parameter)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A name in a URL as the parameter it is or the constant it stands for.</summary>
    private List<UrlPart> Resolved(string path, ScriptDeclaration declaration, UrlPart part, int depth)
    {
        if (part.Kind != UrlPartKind.Name)
        {
            return [part];
        }

        if (IndexOf(declaration, part.Text) is >= 0 and var at)
        {
            return [new UrlPart(UrlPartKind.Name, $"{Parameter}{at}")];
        }

        return depth < MaxConstants && modules.Target(path, part.Text) is { } target && modules.Declaration(target) is { Value: { } value } constant
            ? Constant(target.Path, constant, value, depth + 1)
            : [new UrlPart(UrlPartKind.Unknown)];
    }

    // Kept, because a text of a hundred constants that each hold a hundred more is otherwise put together that often.
    private List<UrlPart> Constant(string path, ScriptDeclaration constant, IReadOnlyList<UrlPart> value, int depth)
    {
        if (!_constants.TryGetValue((path, constant.Name), out List<UrlPart>? parts))
        {
            _constants[(path, constant.Name)] = parts = [.. value.SelectMany(p => Resolved(path, constant, p, depth)).Take(MaxParts)];
        }

        return parts;
    }

    private static ScriptRequest? Finished(Raw raw)
    {
        string url = TextOf(raw.Url);
        if (raw.Prefix.Count > 0 && !url.Contains("://", StringComparison.Ordinal))
        {
            url = $"{TextOf(raw.Prefix).TrimEnd('/')}/{url.TrimStart('/')}";
        }

        bool isElsewhere = false;
        if (url.IndexOf("://", StringComparison.Ordinal) is > 0 and var scheme)
        {
            string rest = url[(scheme + 3)..];
            int slash = rest.IndexOf('/', StringComparison.Ordinal);
            string host = (slash < 0 ? rest : rest[..slash]).Split(':')[0];
            isElsewhere = host is not ("localhost" or "127.0.0.1") && !host.Contains('*', StringComparison.Ordinal);
            url = slash < 0 ? "" : rest[slash..];
        }

        // ${baseUrl}/orders: what comes before the first slash is only known when it runs.
        bool isOpen = url.StartsWith('*');
        if (isOpen)
        {
            int slash = url.IndexOf('/', StringComparison.Ordinal);
            url = slash < 0 ? "" : url[slash..];
        }

        string[] segments = url.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.All(s => s.Contains('*', StringComparison.Ordinal)) ? null
            : new ScriptRequest(raw.Method.Kind == MethodSourceKind.Literal ? raw.Method.Text : null, string.Join('/', segments), isOpen, raw.IsGuess || isElsewhere, raw.Line, raw.End);
    }

    private static string TextOf(List<UrlPart> parts) =>
        string.Concat(parts.TakeWhile(p => p.Kind != UrlPartKind.Query).Select(p => p.Kind == UrlPartKind.Literal ? p.Text.Replace("*", "", StringComparison.Ordinal) : "*"));

    /// <summary>A request whose names are all parameters of the declaration it is in.</summary>
    private sealed record Raw(List<UrlPart> Prefix, List<UrlPart> Url, MethodSource Method, int Line, int End)
    {
        public bool IsGuess { get; init; }
    }
}

/// <param name="Verb">"GET"; null when it is chosen at run time.</param>
/// <param name="Path">"api/orders/*", with a <c>*</c> for what is only known at run time.</param>
/// <param name="IsOpen">Something unknown comes before the path: a base URL from the environment.</param>
/// <param name="IsGuess">It may not be a request to this repository at all.</param>
/// <param name="End">Where its call ends in the file. In <c>fetch(url).then(show)</c> two calls start at one place.</param>
internal sealed record ScriptRequest(string? Verb, string Path, bool IsOpen, bool IsGuess, int Line, int End);
