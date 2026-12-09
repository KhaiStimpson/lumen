using System.Text.RegularExpressions;
using Lumen.Roslyn.Slicing;

namespace Lumen.Roslyn.Symbols.Web;

internal sealed partial class WebCode
{
    /// <summary>Everything a file's links need from the rest of the side: the graph, the resolver and cross-file names.</summary>
    private sealed partial class Context
    {
        private static readonly HashSet<string> HtmlElements = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "abbr", "address", "article", "aside", "audio", "b", "blockquote", "body", "br", "button", "canvas", "caption", "code", "col",
            "colgroup", "dd", "details", "div", "dl", "dt", "em", "fieldset", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
            "head", "header", "hr", "html", "i", "iframe", "img", "input", "label", "legend", "li", "link", "main", "meta", "nav", "ol",
            "optgroup", "option", "output", "p", "pre", "progress", "script", "section", "select", "small", "span", "strong", "style", "sub",
            "summary", "sup", "svg", "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title", "tr", "u", "ul",
            "video", "partial", "environment", "cache", "text", "dialog", "picture", "slot", "data", "datalist", "font-face",
        };

        private readonly WebCode _web;
        private readonly CodeWorkspace _workspace;
        private readonly RepositoryIndex _index;
        private readonly LinkGraph _graph;
        private readonly LinkResolver.Navigator _nav;
        private readonly IReadOnlyDictionary<string, RazorDocument> _razor;
        private readonly IReadOnlyDictionary<string, ScriptModel> _scripts;
        private readonly IReadOnlyDictionary<string, StyleModel> _styles;
        private readonly IReadOnlyDictionary<string, List<ScriptModel>> _inline;
        private readonly Dictionary<string, TextLines> _lines = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PlaceTarget>> _classRules = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PlaceTarget>> _classUses = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(string View, PlaceTarget Target)>> _ids = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<PlaceTarget>> _globals = new(StringComparer.Ordinal);
        private readonly HashSet<string> _globalRoots = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, PlaceTarget>> _exports = new(StringComparer.Ordinal);
        private readonly Dictionary<(StyleNameKind, string), List<PlaceTarget>> _styleNames = [];
        private readonly Dictionary<string, List<(string View, PlaceTarget Target)>> _controls = new(StringComparer.OrdinalIgnoreCase);

        public Context(
            WebCode web,
            CodeWorkspace workspace,
            RepositoryIndex index,
            LinkGraph graph,
            LinkResolver.Navigator nav,
            IReadOnlyDictionary<string, RazorDocument> razor,
            IReadOnlyDictionary<string, ScriptModel> scripts,
            IReadOnlyDictionary<string, StyleModel> styles,
            IReadOnlyDictionary<string, List<ScriptModel>> inline)
        {
            _web = web;
            _workspace = workspace;
            _index = index;
            _graph = graph;
            _nav = nav;
            _razor = razor;
            _scripts = scripts;
            _styles = styles;
            _inline = inline;

            foreach ((string path, StyleModel style) in styles)
            {
                foreach (StyleSelector selector in style.Selectors.Where(s => s.IsClass))
                {
                    Add(_classRules, selector.Name, Place("class:" + selector.Name, path, selector.Start, selector.Length, "." + selector.Name, CodeSymbolKind.StyleRule));
                }

                foreach (StyleName name in style.Names.Where(n => n.IsDefinition))
                {
                    string key = StyleKey(path, name.Kind, name.Name);
                    if (!_styleNames.TryGetValue((name.Kind, name.Name), out List<PlaceTarget>? list))
                    {
                        _styleNames[(name.Kind, name.Name)] = list = [];
                    }

                    list.Add(Place(key, path, name.Start, name.Length, StyleDisplay(name.Kind, name.Name, path), CodeSymbolKind.StyleRule));
                }
            }

            foreach ((string path, RazorDocument document) in razor)
            {
                foreach (RazorElement element in document.Elements)
                {
                    if ((element.Attribute("id") ?? element.Attribute("ID")) is { HasValue: true } id && Literal(document.Text, id) is { } value)
                    {
                        Add(_ids, value, (path, Place(IdKey(path, value), path, id.ValueStart, id.ValueLength, "#" + value, CodeSymbolKind.Element)));
                    }

                    if (element.Attribute("class") is { HasValue: true } classes)
                    {
                        foreach ((int start, int length, string name) in ClassTokens(document.Text, classes))
                        {
                            Add(_classUses, name, Place("class:" + name, path, start, length, "." + name, CodeSymbolKind.Element));
                        }
                    }
                }

                if (KindOf(path) == WebFileKind.WebForms)
                {
                    foreach (Match register in RegisterDirective().Matches(document.Text))
                    {
                        Group? src = AttributeIn(register.Value, "Src");
                        Group? prefix = AttributeIn(register.Value, "TagPrefix");
                        Group? tag = AttributeIn(register.Value, "TagName");
                        if (src is { } s && prefix is { } p && tag is { } t && nav.Virtual(path, s.Value) is { } control)
                        {
                            Add(_controls, path + "|" + p.Value + ":" + t.Value, (control, FileTarget(control)));
                        }
                    }
                }
            }

            foreach ((string path, ScriptModel script) in scripts.Select(kv => (kv.Key, kv.Value)).Concat(inline.SelectMany(kv => kv.Value.Select(v => (kv.Key, v)))))
            {
                foreach (ScriptGlobal global in script.Globals.Where(g => g.IsDefinition))
                {
                    Add(_globals, global.Name, Place("jsg:" + global.Name, path, global.Start, global.Length, global.Name, CodeSymbolKind.Method));
                    _globalRoots.Add(global.Name.Split('.')[0]);
                }
            }

            foreach ((string path, ScriptModel script) in scripts)
            {
                Dictionary<string, PlaceTarget> exports = new Dictionary<string, PlaceTarget>(StringComparer.Ordinal);
                foreach (ScriptExport export in script.Exports)
                {
                    exports[export.Name] = export.Declaration >= 0
                        ? DeclarationTarget(path, script, export.Declaration)
                        : Place("jsx:" + path + ":" + export.Name, path, export.Start, export.Length, export.Name, CodeSymbolKind.Unknown);
                }

                _exports[path] = exports;
            }
        }

        private static void Add<T>(Dictionary<string, List<T>> map, string key, T value)
        {
            if (!map.TryGetValue(key, out List<T>? list))
            {
                map[key] = list = [];
            }

            list.Add(value);
        }

        public static string IdKey(string view, string id) => "id:" + view + "#" + id;

        private static string StyleKey(string path, StyleNameKind kind, string name) => "style:" + path + ":" + kind + ":" + name;

        private static string StyleDisplay(StyleNameKind kind, string name, string path) => kind switch
        {
            StyleNameKind.Variable => (System.IO.Path.GetExtension(path).Equals(".less", StringComparison.OrdinalIgnoreCase) ? "@" : "$") + name,
            StyleNameKind.Mixin => "@mixin " + name,
            _ => "@function " + name,
        };

        private TextLines LinesOf(string path)
        {
            lock (_lines)
            {
                if (!_lines.TryGetValue(path, out TextLines? lines))
                {
                    _lines[path] = lines = new TextLines(_web.TextOf(path) ?? "");
                }

                return lines;
            }
        }

        private PlaceTarget Place(string key, string path, int offset, int length, string name, CodeSymbolKind kind)
        {
            (int line, int column) = LinesOf(path).Position(offset);
            return new PlaceTarget(key, path, line, column, length, name, kind);
        }

        private PlaceTarget DeclarationTarget(string path, ScriptModel script, int declaration)
        {
            ScriptDeclaration d = script.Declarations[declaration];
            return Place("js:" + path + ":" + d.Start, path, d.Start, d.Length, d.Name, d.Kind);
        }

        /// <summary>A literal attribute value (no Razor in it), or null.</summary>
        private static string? Literal(string text, RazorAttribute attribute)
        {
            if (!attribute.HasValue || attribute.ValueLength == 0)
            {
                return null;
            }

            string value = text.Substring(attribute.ValueStart, attribute.ValueLength);
            return value.Contains('@', StringComparison.Ordinal) || value.Contains("<%", StringComparison.Ordinal) || value.Contains('{', StringComparison.Ordinal) ? null : value.Trim();
        }

        /// <summary>The class names in a class attribute, skipping any with Razor in or next to them.</summary>
        private static IEnumerable<(int Start, int Length, string Name)> ClassTokens(string text, RazorAttribute attribute)
        {
            int i = attribute.ValueStart;
            int end = attribute.ValueStart + attribute.ValueLength;
            while (i < end)
            {
                while (i < end && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                int start = i;
                while (i < end && !char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i > start)
                {
                    string name = text[start..i];
                    if (ClassName().IsMatch(name))
                    {
                        yield return (start, i - start, name);
                    }
                }
            }
        }

        // ---------------------------------------------------------------- files

        public WebFile? FileFor(string path) => KindOf(path) switch
        {
            WebFileKind.Razor when _razor.TryGetValue(path, out RazorDocument? document) => Razor(path, document),
            WebFileKind.WebForms when _razor.TryGetValue(path, out RazorDocument? document) => WebForms(path, document),
            WebFileKind.Script when _scripts.TryGetValue(path, out ScriptModel? script) => Script(path, script),
            WebFileKind.Style when _styles.TryGetValue(path, out StyleModel? style) => Style(path, style),
            WebFileKind.CSharp => CSharp(path),
            _ => null,
        };

        /// <summary>
        /// Adds a link when it resolved to at most <paramref name="max"/> targets, and counts it. <paramref name="severalAreOne"/>
        /// says several targets are one answer (a view component's class and view, a bundle's inputs, a class's rules),
        /// not an ambiguity.
        /// </summary>
        private void Link(WebFile file, int offset, int length, string name, string reason, UsageKind usage, IReadOnlyList<WebTarget> targets, string statistic, int max = MaxCandidates, bool severalAreOne = false)
        {
            _web.Count(statistic, severalAreOne ? Math.Min(1, targets.Count) : targets.Count);
            if (targets.Count == 0)
            {
                _web.Unresolved(statistic, file.Path, file.Lines.Position(offset).Line, name);
            }

            if (targets.Count == 0 || targets.Count > max || length <= 0)
            {
                return;
            }

            (int line, int column) = file.Lines.Position(offset);
            int lineEnd = file.Lines.LineEnd(line);
            int clipped = Math.Min(length, lineEnd - offset);
            if (clipped <= 0)
            {
                return;
            }

            file.Links.Add(new WebLink(line, column, clipped, name, reason, usage, [.. targets.DistinctBy(t => (t.Key, (t as PlaceTarget)?.Path, (t as PlaceTarget)?.Line, (t as PlaceTarget)?.Column))]));
        }

        private static void Declare(WebFile file, int offset, int length, string key, string name, CodeSymbolKind kind, string detail)
        {
            (int line, int column) = file.Lines.Position(offset);
            file.Declarations.Add(new WebDeclaration(line, column, length, key, name, kind, detail));
        }

        private CSharpTarget? TypeTarget(TypeInfo type) => new(CSharpKey(type.QualifiedName), type.Path, type.QualifiedName, null);

        /// <summary>"path::Type.Member" (the graph's member node) as a C# target.</summary>
        private CSharpTarget? MemberTarget(string node)
        {
            int at = node.IndexOf("::", StringComparison.Ordinal);
            if (at < 0 || !_index.CSharp.TryGetValue(node[..at], out CSharpFile? file))
            {
                return null;
            }

            string rest = node[(at + 2)..];
            int dot = rest.LastIndexOf('.');
            if (dot < 0)
            {
                return null;
            }

            string typeName = rest[..dot];
            string member = rest[(dot + 1)..];
            TypeInfo? type = file.Types.FirstOrDefault(t => t.SimpleName == typeName || t.Name == typeName);
            return type is null ? null : new CSharpTarget(CSharpKey(type.QualifiedName, member), file.Path, type.QualifiedName, member);
        }

        private static string FileName(string path) => System.IO.Path.GetFileName(path);

        // ---------------------------------------------------------------- Razor

        private WebFile Razor(string path, RazorDocument document)
        {
            string text = document.Text;
            WebFile file = new WebFile(path, WebFileKind.Razor, text) { Razor = document };
            string name = FileName(path);
            RazorFile? view = _index.Razor.GetValueOrDefault(path);
            List<(int Start, int Length)> code = document.CSharpSpans.OrderBy(s => s.Start).ToList();
            bool InCode(int offset) => code.Any(s => offset >= s.Start && offset < s.Start + s.Length);

            Elements(file, path, document);

            // Partials, view components, page links and layouts written in C#.
            foreach (Match m in PartialCall().Matches(text).Where(m => InCode(m.Groups["name"].Index)))
            {
                PartialLink(file, path, m.Groups["name"].Index, m.Groups["name"].Value);
            }

            foreach (Match m in ComponentCall().Matches(text).Where(m => InCode(m.Groups["name"].Index)))
            {
                ViewComponentLink(file, m.Groups["name"].Index, m.Groups["name"].Length, m.Groups["name"].Value, name);
            }

            foreach (Match m in PageCall().Matches(text).Where(m => InCode(m.Groups["page"].Index)))
            {
                PageLink(file, path, m.Groups["page"].Index, m.Groups["page"].Value, name, m.Groups["call"].Value);
                if (m.Groups["handler"].Success)
                {
                    HandlerLink(file, path, m.Groups["handler"].Index, m.Groups["handler"].Value, m.Groups["page"].Value, name);
                }
            }

            foreach (Match m in LayoutAssignment().Matches(text).Where(m => InCode(m.Groups["name"].Index)))
            {
                string? target = _nav.View(path, m.Groups["name"].Value);
                Link(file, m.Groups["name"].Index, m.Groups["name"].Length, m.Groups["name"].Value, target is null ? "" : $"`{name}` uses layout `{System.IO.Path.GetFileNameWithoutExtension(target)}` ({target})",
                    UsageKind.Render, target is null || target == path ? [] : [FileTarget(target)], "Layout");
            }

            // @model, @inject and @using are C# in the projection; without one they still link to the type.
            if (_web.ProjectionOf(path) is null && view is not null)
            {
                foreach (RazorDirective directive in document.Directives.Where(d => d.Keyword is "model" or "inject" && d.Parts.Count > 0))
                {
                    (int start, int length) = directive.Parts[0];
                    string typeName = text.Substring(start, length);
                    List<TypeInfo> types = directive.Keyword == "model" ? _nav.Names.ResolveRazorModelTypes(typeName, view) : _nav.Names.ResolveRazorModel(typeName, view) is { } one ? [one] : [];
                    Link(file, start, length, typeName, $"`{name}` {(directive.Keyword == "model" ? "is typed with" : "injects")} `{typeName}`", UsageKind.ViewModel,
                        [.. types.Select(TypeTarget).OfType<WebTarget>()], directive.Keyword == "model" ? "Model" : "Inject");
                }
            }

            InlineScripts(file, path, document);
            RazorOutline(file, document);
            return file;
        }

        private void Elements(WebFile file, string path, RazorDocument document)
        {
            string text = document.Text;
            string name = FileName(path);
            Dictionary<string, List<(string Element, TypeInfo Type)>> attributeHelpers = _nav.AttributeTagHelpers();
            foreach (RazorElement element in document.Elements)
            {
                string tag = element.Name.ToLowerInvariant();
                if ((element.Attribute("id") ?? element.Attribute("ID")) is { HasValue: true } id && Literal(text, id) is { } idValue)
                {
                    Declare(file, id.ValueStart, id.ValueLength, IdKey(path, idValue), "#" + idValue, CodeSymbolKind.Element, $"<{element.Name} id=\"{idValue}\"> in {name}");
                }

                if (tag == "partial" && element.Attribute("name") is { } partial && Literal(text, partial) is { } partialName)
                {
                    PartialLink(file, path, partial.ValueStart, partialName);
                }
                else if (tag.StartsWith("vc:", StringComparison.Ordinal))
                {
                    ViewComponentLink(file, element.NameStart, element.Name.Length, MarkupReaders.Pascal(tag), name);
                }
                else if (tag.Contains('-', StringComparison.Ordinal) && !HtmlElements.Contains(tag) && KindOf(path) == WebFileKind.Razor)
                {
                    TypeInfo? helper = _nav.TagHelper(tag);
                    Link(file, element.NameStart, element.Name.Length, element.Name, helper is null ? "" : $"`<{element.Name}>` is tag helper `{helper.SimpleName}`",
                        UsageKind.TagHelper, helper is null ? [] : [TypeTarget(helper)!], "TagHelper");
                }

                foreach (RazorAttribute attribute in element.Attributes)
                {
                    string attr = attribute.Name.ToLowerInvariant();
                    if (attributeHelpers.TryGetValue(attr, out List<(string Element, TypeInfo Type)>? helpers) && KindOf(path) == WebFileKind.Razor)
                    {
                        List<TypeInfo> matching = helpers.Where(h => h.Element is "*" || h.Element == tag).Select(h => h.Type).DistinctBy(t => t.QualifiedName).ToList();
                        if (matching.Count > 0)
                        {
                            Link(file, attribute.NameStart, attribute.Name.Length, attribute.Name, $"`{attribute.Name}` on `<{element.Name}>` is handled by tag helper {string.Join(" and ", matching.Select(t => $"`{t.SimpleName}`"))}",
                                UsageKind.TagHelper, [.. matching.Select(TypeTarget).OfType<WebTarget>()], "TagHelper", severalAreOne: true);
                        }
                    }

                    string? value = Literal(text, attribute);
                    switch (attr)
                    {
                        case "asp-page" when value is not null:
                            PageLink(file, path, attribute.ValueStart, value, name, "asp-page");
                            break;
                        case "asp-page-handler" when value is not null:
                            string? page = element.Attribute("asp-page") is { } p ? Literal(text, p) ?? "@" : null;
                            HandlerLink(file, path, attribute.ValueStart, value, page, name);
                            break;
                        case "src" or "asp-src-include" when tag == "script" && value is not null:
                        case "href" or "asp-href-include" when tag == "link" && value is not null && (value.EndsWith(".css", StringComparison.OrdinalIgnoreCase) || value.Contains('*', StringComparison.Ordinal)):
                        case "path" when tag == "asp:scriptreference" && value is not null:
                            LoadLink(file, path, attribute.ValueStart, attribute.ValueLength, value!, name);
                            break;
                        case "class" when attribute.HasValue:
                            foreach ((int start, int length, string className) in ClassTokens(text, attribute))
                            {
                                if (_classRules.TryGetValue(className, out List<PlaceTarget>? rules))
                                {
                                    Link(file, start, length, "." + className, $"class `{className}` is styled in {Describe(rules.Select(r => r.Path))}", UsageKind.Markup, rules, "Class", MaxClassTargets, severalAreOne: true);
                                }
                            }

                            break;
                    }
                }

                // A WebForms user control registered with <%@ Register TagPrefix TagName Src %>.
                if (tag.Contains(':', StringComparison.Ordinal) && _controls.TryGetValue(path + "|" + element.Name, out List<(string View, PlaceTarget Target)>? controls))
                {
                    Link(file, element.NameStart, element.Name.Length, element.Name, $"`<{element.Name}>` is user control `{FileName(controls[0].View)}`", UsageKind.Render, [.. controls.Select(c => c.Target)], "Control");
                }
            }
        }

        private static string Describe(IEnumerable<string> paths)
        {
            List<string> distinct = paths.Distinct(StringComparer.Ordinal).ToList();
            return distinct.Count == 0 ? "no file" : distinct.Count == 1 ? $"`{System.IO.Path.GetFileName(distinct[0])}`" : $"`{System.IO.Path.GetFileName(distinct[0])}` and {distinct.Count - 1} other file{(distinct.Count == 2 ? "" : "s")}";
        }

        private void PartialLink(WebFile file, string path, int offset, string partialName)
        {
            string? target = _nav.View(path, partialName);
            Link(file, offset, partialName.Length, partialName, target is null ? "" : $"`{FileName(path)}` renders partial `{System.IO.Path.GetFileNameWithoutExtension(target)}` ({target})",
                UsageKind.Render, target is null ? [] : [FileTarget(target)], "Partial");
        }

        private void ViewComponentLink(WebFile file, int offset, int length, string component, string from)
        {
            List<WebTarget> targets = new List<WebTarget>();
            foreach (string target in _nav.ViewComponent(component))
            {
                if (_index.CSharp.TryGetValue(target, out CSharpFile? cs))
                {
                    TypeInfo? type = cs.Types.FirstOrDefault(t => t.SimpleName == component + "ViewComponent" || t.AttributeText.Any(a => a.StartsWith("ViewComponent", StringComparison.Ordinal) && a.Contains($"\"{component}\"", StringComparison.Ordinal)))
                        ?? (cs.Types.Count > 0 ? cs.Types[0] : null);
                    if (type is not null)
                    {
                        targets.Add(TypeTarget(type)!);
                    }
                }
                else
                {
                    targets.Add(FileTarget(target));
                }
            }

            Link(file, offset, length, component, $"`{from}` invokes view component `{component}`", UsageKind.Render, targets, "ViewComponent", max: 6, severalAreOne: true);
        }

        private void PageLink(WebFile file, string path, int offset, string page, string from, string how)
        {
            LinkResolver.PageRoute? target = _nav.Page(ViewOf(path), page);
            Link(file, offset, page.Length, page, target is null ? "" : $"`{from}` links to page `{LinkResolver.Navigator.Title(target.View)}` (`{how}`)", UsageKind.Request,
                target is null ? [] : [FileTarget(target.View)], "PageLink");
        }

        /// <summary>A .cshtml.cs page model's links resolve relative to its view.</summary>
        private string ViewOf(string path) => path.EndsWith(".cshtml.cs", StringComparison.OrdinalIgnoreCase) && _index.Razor.ContainsKey(path[..^3]) ? path[..^3] : path;

        /// <summary>
        /// <c>asp-page-handler="Save"</c>: the handler on the element's <c>asp-page</c>, else on this page; on a partial,
        /// each page that renders it and has the handler (the slicer's host links).
        /// </summary>
        private void HandlerLink(WebFile file, string path, int offset, string handler, string? page, string from)
        {
            List<string> members = new List<string>();
            string view = ViewOf(path);
            LinkResolver.PageRoute? route = page is null ? _nav.PageOfView(view) : page.StartsWith('@') ? null : _nav.Page(view, page);
            if (route?.PageModel is { } model && _index.CSharp.TryGetValue(model, out CSharpFile? cs))
            {
                members.AddRange(LinkResolver.Navigator.Handlers(cs, handler));
            }
            else if (page is null || page.StartsWith('@'))
            {
                int line = file.Lines.Position(offset).Line;
                members.AddRange(_graph.To(path).Where(l => l.Line == line && l.From.Contains("::", StringComparison.Ordinal) && l.Kind == EdgeKind.Ajax).Select(l => l.From));
                members.AddRange(_graph.From(path).Where(l => l.Line == line && l.To.Contains("::", StringComparison.Ordinal) && l.Kind is EdgeKind.Ajax or EdgeKind.Possible).Select(l => l.To));
                members = [.. members.Where(m => LinkResolver.HandlerParts(m.Split('.')[^1]).Name.Equals(handler, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal)];
            }

            List<WebTarget> targets = members.Select(MemberTarget).OfType<WebTarget>().ToList();
            string where = route is not null ? $" on page `{LinkResolver.Navigator.Title(route.View)}`" : targets.Count > 1 ? $" on the {targets.Count} pages that render it" : "";
            Link(file, offset, handler.Length, handler, $"`{from}` posts to handler `{handler}`{where}", UsageKind.Request, targets, "Handler", max: 6, severalAreOne: route is not null || page is null);
        }

        private void LoadLink(WebFile file, string path, int offset, int length, string value, string from)
        {
            if (value.StartsWith("http", StringComparison.OrdinalIgnoreCase) || value.StartsWith("//", StringComparison.Ordinal))
            {
                return;
            }

            List<string> targets = KindOf(path) == WebFileKind.WebForms ? (_nav.Virtual(path, value) is { } t ? [t] : []) : _nav.Scripts(path, value);
            bool built = KindOf(path) != WebFileKind.WebForms && _nav.IsBuildOutput(value);
            string what = built ? $"bundle `{value}`, built from {Describe(targets)}" : targets.Count > 1 ? $"{targets.Count} files matching `{value}`" : targets.Count == 1 ? $"`{FileName(targets[0])}`" : "";
            Link(file, offset, length, value, $"`{from}` loads {what}", UsageKind.Load, [.. targets.Select(FileTarget)], built ? "Bundle" : "Script", max: 30, severalAreOne: true);
        }

        /// <summary>Scripts inside a view: their own names, AJAX URLs to handlers, and ids and classes they select.</summary>
        private void InlineScripts(WebFile file, string path, RazorDocument document)
        {
            List<ScriptModel> models = _inline.GetValueOrDefault(path) ?? [];
            foreach (ScriptModel model in models)
            {
                ScriptNames(file, path, model);
            }

            foreach (RazorElement element in document.Elements.Where(e => e.Name.Equals("script", StringComparison.OrdinalIgnoreCase) && e.RawContent.Start >= 0 && e.Attribute("src") is null))
            {
                (int start, int length) = element.RawContent;
                ScriptPatterns(file, path, document.Text, start, start + length, inView: true);
            }
        }

        private static void RazorOutline(WebFile file, RazorDocument document)
        {
            foreach (RazorBlock block in document.Blocks.OrderBy(b => b.Start))
            {
                string label = block.Kind switch { "code" => "@{ }", "section" => "@" + block.Label, _ => block.Label.StartsWith('@') ? block.Label : "@" + block.Label };
                file.AddFold(block.Start, block.End, CodeFoldKind.Block, label);
                if (block.Kind is "section" or "functions" or "code" && block.Kind != "code")
                {
                    (int line, int column) = file.Lines.Position(block.LabelStart);
                    int end = file.Lines.Position(Math.Max(block.Start, block.End - 1)).Line;
                    file.Outline.Add(new OutlineEntry(block.Kind == "section" ? block.Label["section ".Length..] : "@" + block.Kind, block.Kind == "section" ? CodeSymbolKind.Section : CodeSymbolKind.Class,
                        line, column, block.LabelLength, end, 0, block.Kind == "section" ? "@" + block.Label : "@" + block.Kind, false));
                }
            }

            foreach (RazorElement element in document.Elements)
            {
                if (element.End > element.TagEnd)
                {
                    file.AddFold(element.Start, element.End, CodeFoldKind.Block, "<" + element.Name + ">…");
                }

                if (element.Name.Equals("form", StringComparison.OrdinalIgnoreCase))
                {
                    string? handler = element.Attribute("asp-page-handler") is { } h ? Literal(document.Text, h) : null;
                    string? id = element.Attribute("id") is { } i ? Literal(document.Text, i) : null;
                    string label = handler is not null ? "form → " + handler : id is not null ? "form #" + id : "form";
                    (int line, int column) = file.Lines.Position(element.NameStart);
                    file.Outline.Add(new OutlineEntry(label, CodeSymbolKind.Element, line, column, element.Name.Length, file.Lines.Position(Math.Max(element.Start, element.End - 1)).Line, 0, label, false));
                }
            }

            foreach (Match comment in RazorComment().Matches(document.Text))
            {
                file.AddFold(comment.Index, comment.Index + comment.Length, CodeFoldKind.Comment, comment.Value.StartsWith("@*", StringComparison.Ordinal) ? "@* … *@" : "<!-- … -->");
            }

            file.Outline.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));
            file.Folds.Sort((a, b) => a.StartLine != b.StartLine ? a.StartLine.CompareTo(b.StartLine) : b.EndLine.CompareTo(a.EndLine));
        }

        // ---------------------------------------------------------------- WebForms

        private WebFile WebForms(string path, RazorDocument document)
        {
            string text = document.Text;
            WebFile file = new WebFile(path, WebFileKind.WebForms, text) { Razor = document };
            string name = FileName(path);
            foreach (Match directive in PageDirective().Matches(text))
            {
                foreach (string attribute in (string[])["CodeBehind", "CodeFile"])
                {
                    if (AttributeIn(directive.Value, attribute) is { } value)
                    {
                        string? target = _nav.Virtual(path, value.Value) ?? (_index.CSharp.ContainsKey(path + ".cs") ? path + ".cs" : null);
                        Link(file, directive.Index + value.Index, value.Length, value.Value, $"`{name}` has its code-behind in `{(target is null ? value.Value : FileName(target))}`", UsageKind.Markup,
                            target is null ? [] : [FileTarget(target)], "CodeBehind");
                    }
                }

                if (AttributeIn(directive.Value, "Inherits") is { } inherits)
                {
                    string qualified = inherits.Value.Split(',')[0].Trim();
                    List<TypeInfo> types = _index.Types.Where(t => t.QualifiedName == qualified).DistinctBy(t => t.QualifiedName).ToList();
                    if (types.Count == 0)
                    {
                        types = [.. _index.Named(qualified[(qualified.LastIndexOf('.') + 1)..]).DistinctBy(t => t.QualifiedName)];
                    }

                    Link(file, directive.Index + inherits.Index, inherits.Length, qualified, $"`{name}` is a `{qualified}`", UsageKind.ViewModel, [.. types.Select(TypeTarget).OfType<WebTarget>()], "Inherits");
                }

                foreach (string attribute in (string[])["MasterPageFile", "VirtualPath"])
                {
                    if (AttributeIn(directive.Value, attribute) is { } master)
                    {
                        string? target = _nav.Virtual(path, master.Value);
                        Link(file, directive.Index + master.Index, master.Length, master.Value, target is null ? "" : $"`{name}` uses master page `{FileName(target)}`", UsageKind.Render,
                            target is null || target == path ? [] : [FileTarget(target)], "MasterPage");
                    }
                }
            }

            foreach (Match register in RegisterDirective().Matches(text))
            {
                if (AttributeIn(register.Value, "Src") is { } src)
                {
                    string? target = _nav.Virtual(path, src.Value);
                    Link(file, register.Index + src.Index, src.Length, src.Value, target is null ? "" : $"`{name}` registers user control `{FileName(target)}`", UsageKind.Render,
                        target is null ? [] : [FileTarget(target)], "Control");
                }
            }

            Elements(file, path, document);
            InlineScripts(file, path, document);
            RazorOutline(file, document);
            return file;
        }

        private static Group? AttributeIn(string directive, string attribute) =>
            Regex.Match(directive, @"\b" + attribute + @"\s*=\s*""(?<v>[^""]+)""", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)) is { Success: true } m ? m.Groups["v"] : null;

        // ---------------------------------------------------------------- C#

        /// <summary>A C# file's links into markup: <c>RedirectToPage("/X")</c>, <c>Url.Page</c>, <c>Partial("_X")</c>, <c>ViewComponent("X")</c>.</summary>
        private WebFile? CSharp(string path)
        {
            string? text = _web.TextOf(path);
            if (text is null || !(text.Contains("Page(", StringComparison.Ordinal) || text.Contains("Partial(", StringComparison.Ordinal) || text.Contains("ViewComponent(", StringComparison.Ordinal)))
            {
                return null;
            }

            WebFile file = new WebFile(path, WebFileKind.CSharp, text);
            string name = FileName(path);
            foreach (Match m in PageCall().Matches(text))
            {
                PageLink(file, path, m.Groups["page"].Index, m.Groups["page"].Value, name, m.Groups["call"].Value);
                if (m.Groups["handler"].Success)
                {
                    HandlerLink(file, path, m.Groups["handler"].Index, m.Groups["handler"].Value, m.Groups["page"].Value, name);
                }
            }

            foreach (Match m in CSharpPartial().Matches(text))
            {
                PartialLink(file, ViewOf(path), m.Groups["name"].Index, m.Groups["name"].Value);
            }

            foreach (Match m in CSharpViewComponent().Matches(text))
            {
                ViewComponentLink(file, m.Groups["name"].Index, m.Groups["name"].Length, m.Groups["name"].Value, name);
            }

            return file.Links.Count == 0 ? null : file;
        }

        [GeneratedRegex(@"(?:@\*.*?\*@|<!--.*?-->)", RegexOptions.Singleline)]
        private static partial Regex RazorComment();

        [GeneratedRegex(@"Html\.(?:Render)?Partial(?:Async)?\(\s*""(?<name>[^""]+)""")]
        private static partial Regex PartialCall();

        [GeneratedRegex(@"Component\.InvokeAsync\(\s*""(?<name>[^""]+)""")]
        private static partial Regex ComponentCall();

        [GeneratedRegex(@"(?<call>Url\.Page|RedirectToPage(?:Permanent)?(?:PreserveMethod)?)\(\s*""(?<page>[^""]+)""(?:\s*,\s*""(?<handler>\w+)"")?")]
        private static partial Regex PageCall();

        [GeneratedRegex(@"(?<=^[ \t]*|[{;][ \t]*)Layout\s*=\s*""(?<name>[^""]+)""", RegexOptions.Multiline)]
        private static partial Regex LayoutAssignment();

        [GeneratedRegex(@"<%@\s*(?:Page|Control|Master|MasterType)\b[^%]*%>", RegexOptions.IgnoreCase)]
        private static partial Regex PageDirective();

        [GeneratedRegex(@"<%@\s*Register\b[^%]*%>", RegexOptions.IgnoreCase)]
        private static partial Regex RegisterDirective();

        [GeneratedRegex(@"\b(?:return\s+)?Partial\(\s*""(?<name>_?\w[\w/\.]*)""")]
        private static partial Regex CSharpPartial();

        [GeneratedRegex(@"\bViewComponent\(\s*""(?<name>\w+)""")]
        private static partial Regex CSharpViewComponent();

        [GeneratedRegex(@"^-?[A-Za-z_][\w-]*$")]
        private static partial Regex ClassName();
    }
}
