using System.Text.RegularExpressions;
using Lumen.Roslyn.Slicing;

namespace Lumen.Roslyn.Symbols.Web;

internal sealed partial class WebCode
{
    private sealed partial class Context
    {
        // ---------------------------------------------------------------- scripts

        private WebFile Script(string path, ScriptModel model)
        {
            string text = _web.TextOf(path) ?? "";
            WebFile file = new WebFile(path, WebFileKind.Script, text);
            ScriptNames(file, path, model);
            ScriptPatterns(file, path, text, 0, text.Length, inView: false);
            file.Outline.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));
            file.Folds.Sort((a, b) => a.StartLine != b.StartLine ? a.StartLine.CompareTo(b.StartLine) : b.EndLine.CompareTo(a.EndLine));
            return file;
        }

        /// <summary>A script's own names, its imports and exports, dotted globals and plugins, outline and folds.</summary>
        private void ScriptNames(WebFile file, string path, ScriptModel model)
        {
            string name = FileName(path);

            // What each import binding stands for in the module it comes from.
            Dictionary<int, PlaceTarget> imported = new Dictionary<int, PlaceTarget>();
            foreach (ScriptImport import in model.Imports)
            {
                string? target = _nav.Import(path, import.Spec);
                Link(file, import.Start, import.Length, import.Spec, target is null ? "" : $"`{name}` imports `{FileName(target)}`", UsageKind.Load, target is null ? [] : [FileTarget(target)], "Import");
                if (target is null || !_exports.TryGetValue(target, out Dictionary<string, PlaceTarget>? exports))
                {
                    continue;
                }

                foreach ((string importedName, int declaration) in import.Bindings)
                {
                    PlaceTarget? export = importedName == "*" ? FileTarget(target) : exports.GetValueOrDefault(importedName);
                    if (export is null)
                    {
                        continue;
                    }

                    imported[declaration] = export;
                    ScriptDeclaration local = model.Declarations[declaration];
                    (int line, int column) = file.Lines.Position(local.Start);
                    file.Links.Add(new WebLink(line, column, local.Length, local.Name, $"`{local.Name}` is `{importedName}` exported by `{FileName(target)}`", UsageKind.Load, [export]) { IsSymbol = true, Kind = export.Kind });
                }
            }

            foreach (ScriptDeclaration declaration in model.Declarations)
            {
                string detail = declaration.Kind switch
                {
                    CodeSymbolKind.Method => "function " + declaration.Name,
                    CodeSymbolKind.Class => "class " + declaration.Name,
                    CodeSymbolKind.Parameter => "(parameter) " + declaration.Name,
                    _ => "(variable) " + declaration.Name,
                };
                Declare(file, declaration.Start, declaration.Length, "js:" + path + ":" + declaration.Start, declaration.Name, declaration.Kind, detail);
            }

            foreach (ScriptReference reference in model.References)
            {
                ScriptDeclaration declaration = model.Declarations[reference.Declaration];
                PlaceTarget target = imported.GetValueOrDefault(reference.Declaration) ?? DeclarationTarget(path, model, reference.Declaration);
                (int line, int column) = file.Lines.Position(reference.Start);
                file.Links.Add(new WebLink(line, column, reference.Length, declaration.Name, declaration.Name, UsageKind.Reference, [target]) { IsSymbol = true, Kind = declaration.Kind });
            }

            // A function exported through a namespace (Shop.OrderLines = { render: render }) is that member too.
            foreach ((int declaration, string global) in model.Aliases)
            {
                ScriptDeclaration d = model.Declarations[declaration];
                Declare(file, d.Start, d.Length, "jsg:" + global, d.Name, d.Kind, global);
            }

            foreach (ScriptGlobal global in model.Globals)
            {
                if (global.IsDefinition)
                {
                    Declare(file, global.Start, global.Length, "jsg:" + global.Name, global.Name, CodeSymbolKind.Method, global.Name);
                    continue;
                }

                if (!_globals.TryGetValue(global.Name, out List<PlaceTarget>? definitions))
                {
                    // Unresolved only when the repository defines that namespace at all (Shop.*); a library's
                    // globals (Chart.defaults, bootstrap.Modal) and plain method calls aren't links.
                    if (!global.Name.StartsWith("$.fn.", StringComparison.Ordinal) && _globalRoots.Contains(global.Name.Split('.')[0]))
                    {
                        _web.Count("Global", 0);
                    }

                    continue;
                }

                List<PlaceTarget> own = definitions.Where(d => d.Path == path).ToList();
                List<PlaceTarget> targets = own.Count > 0 ? own : definitions;
                string what = global.Name.StartsWith("$.fn.", StringComparison.Ordinal) ? $"jQuery plugin `{global.Name[5..]}`" : $"`{global.Name}`";
                Link(file, global.Start, global.Length, global.Name, $"{what}, defined in {Describe(targets.Select(t => t.Path))}", UsageKind.Reference, targets, "Global");
            }

            foreach (ScriptOutline entry in model.Outline)
            {
                (int line, int column) = file.Lines.Position(entry.Start);
                int end = file.Lines.Position(Math.Max(entry.Start, entry.End - 1)).Line;
                file.Outline.Add(new OutlineEntry(entry.Name, entry.Kind, line, column, entry.Length, end, entry.Depth, entry.Detail, false));
            }

            foreach ((int start, int end, CodeFoldKind kind, string label, int minimum) in model.Folds)
            {
                file.AddFold(start, end, kind, label, minimum);
            }
        }

        /// <summary>
        /// What a script reaches by strings: AJAX URLs to page handlers (as the slicer's graph resolved them for this line),
        /// <c>#id</c> selectors to the element declaring the id, and class selectors to stylesheet rules.
        /// </summary>
        private void ScriptPatterns(WebFile file, string path, string text, int start, int end, bool inView)
        {
            string name = FileName(path);
            string region = text[start..end];
            foreach (Match m in AjaxLiteral().Matches(region))
            {
                Group url = m.Groups["url"];
                int offset = start + url.Index;
                int line = file.Lines.Position(offset).Line;
                Match handler = HandlerInUrl().Match(url.Value);
                List<WebTarget> targets = new List<WebTarget>();
                foreach (Link link in _graph.From(path).Where(l => l.Line == line && l.To.Length > 0 && l.Kind is EdgeKind.Ajax or EdgeKind.Possible))
                {
                    if (link.To.Contains("::", StringComparison.Ordinal))
                    {
                        if (handler.Success && LinkResolver.HandlerParts(link.To.Split('.')[^1]).Name.Equals(handler.Groups["h"].Value, StringComparison.OrdinalIgnoreCase) && MemberTarget(link.To) is { } member)
                        {
                            targets.Add(member);
                        }
                    }
                    else if (!handler.Success && _index.Razor.ContainsKey(link.To) && link.Kind == EdgeKind.Ajax)
                    {
                        targets.Add(FileTarget(link.To));
                    }
                }

                if (!handler.Success && !url.Value.StartsWith('/'))
                {
                    continue;
                }

                string reason = handler.Success ? $"`{name}` calls `?handler={handler.Groups["h"].Value}`" : $"`{name}` calls `{url.Value}`";
                Link(file, offset, url.Length, url.Value, reason, UsageKind.Request, targets, "Ajax", max: 6);
            }

            void IdSelector(int offset, string id)
            {
                int line = file.Lines.Position(offset).Line;
                List<(string View, PlaceTarget Target)> declared = _ids.GetValueOrDefault(id) ?? [];
                List<PlaceTarget> targets;
                if (inView)
                {
                    List<PlaceTarget> here = declared.Where(d => d.View == path).Select(d => d.Target).ToList();
                    targets = here.Count > 0 ? here : declared.Count <= MaxCandidates ? [.. declared.Select(d => d.Target)] : [];
                }
                else
                {
                    HashSet<string> views = _graph.From(path).Where(l => l.Line == line && l.Kind is EdgeKind.IdSelector or EdgeKind.Possible && l.Reason.Contains("`#" + id + "`", StringComparison.Ordinal)).Select(l => l.To).ToHashSet(StringComparer.Ordinal);
                    targets = [.. declared.Where(d => views.Contains(d.View)).Select(d => d.Target)];
                    if (targets.Count == 0 && declared.Count == 1)
                    {
                        targets = [declared[0].Target];
                    }
                }

                Link(file, offset, id.Length, "#" + id, $"`{name}` selects `#{id}`, declared in {Describe(targets.Select(t => t.Path))}", UsageKind.Selector, [.. targets.DistinctBy(t => (t.Path, t.Line, t.Column))], "IdSelector");
            }

            void ClassSelector(int offset, string className)
            {
                if (_classRules.TryGetValue(className, out List<PlaceTarget>? rules))
                {
                    Link(file, offset, className.Length, "." + className, $"`{name}` uses class `{className}`, styled in {Describe(rules.Select(r => r.Path))}", UsageKind.Selector, rules, "ClassSelector", MaxClassTargets, severalAreOne: true);
                }
            }

            foreach (Match m in GetElementById().Matches(region))
            {
                IdSelector(start + m.Groups["id"].Index, m.Groups["id"].Value);
            }

            foreach (Match m in SelectorString().Matches(region))
            {
                Group selector = m.Groups["sel"];
                if (selector.Value.TrimStart().StartsWith('<'))
                {
                    continue;
                }

                foreach (Match token in SelectorToken().Matches(selector.Value))
                {
                    int offset = start + selector.Index + token.Groups["n"].Index;
                    if (token.Groups["k"].Value == "#")
                    {
                        IdSelector(offset, token.Groups["n"].Value);
                    }
                    else
                    {
                        ClassSelector(offset, token.Groups["n"].Value);
                    }
                }
            }

            foreach (Match m in ClassCall().Matches(region))
            {
                Group list = m.Groups["cls"];
                foreach (Match token in ClassWord().Matches(list.Value))
                {
                    ClassSelector(start + list.Index + token.Index, token.Value);
                }
            }
        }

        // ---------------------------------------------------------------- styles

        private WebFile Style(string path, StyleModel model)
        {
            string text = _web.TextOf(path) ?? "";
            WebFile file = new WebFile(path, WebFileKind.Style, text);
            string name = FileName(path);
            StyleFile? style = _index.Styles.GetValueOrDefault(path);
            foreach (StyleImportRef import in model.Imports)
            {
                string? target = style is null ? null : _nav.StyleImport(style, import.Spec);
                Link(file, import.Start, import.Length, import.Spec, target is null ? "" : $"`{name}` imports `{FileName(target)}`", UsageKind.Load, target is null ? [] : [FileTarget(target)], "StyleImport");
            }

            foreach (StyleSelector selector in model.Selectors)
            {
                if (selector.IsClass)
                {
                    Declare(file, selector.Start, selector.Length, "class:" + selector.Name, "." + selector.Name, CodeSymbolKind.StyleRule, "." + selector.Name + " in " + name);
                    List<PlaceTarget> uses = _classUses.GetValueOrDefault(selector.Name) ?? [];
                    int before = file.Links.Count;
                    Link(file, selector.Start, selector.Length, "." + selector.Name, $"class `{selector.Name}` is used in {Describe(uses.Select(u => u.Path))}", UsageKind.Markup,
                        [.. uses.Take(MaxClassTargets)], "ClassUse", max: MaxClassTargets, severalAreOne: true);
                    if (file.Links.Count > before)
                    {
                        // The rule's own link to the markup using it: navigation only, never a usage.
                        file.Links[^1] = file.Links[^1] with { IsUsage = false };
                    }
                }
                else
                {
                    List<(string View, PlaceTarget Target)> declared = _ids.GetValueOrDefault(selector.Name) ?? [];
                    Link(file, selector.Start, selector.Length, "#" + selector.Name, $"`{name}` styles `#{selector.Name}`, declared in {Describe(declared.Select(d => d.View))}", UsageKind.Selector,
                        declared.Count <= MaxCandidates ? [.. declared.Select(d => d.Target)] : [], "IdSelector");
                }
            }

            // Sass and Less names: this file's own, then what it imports (at any depth), then the one definition anywhere.
            List<string> imported = new List<string>();
            Queue<string> queue = new Queue<string>([path]);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            while (queue.Count > 0)
            {
                string next = queue.Dequeue();
                if (!seen.Add(next))
                {
                    continue;
                }

                imported.Add(next);
                foreach (Link link in _graph.From(next).Where(l => l.Kind == EdgeKind.Imports))
                {
                    queue.Enqueue(link.To);
                }
            }

            foreach (StyleName styleName in model.Names)
            {
                if (styleName.IsDefinition)
                {
                    Declare(file, styleName.Start, styleName.Length, StyleKey(path, styleName.Kind, styleName.Name), StyleDisplay(styleName.Kind, styleName.Name, path), CodeSymbolKind.StyleRule, StyleDisplay(styleName.Kind, styleName.Name, path));
                    continue;
                }

                List<PlaceTarget> definitions = _styleNames.GetValueOrDefault((styleName.Kind, styleName.Name)) ?? [];
                List<PlaceTarget> targets = [];
                foreach (string candidate in imported)
                {
                    targets = [.. definitions.Where(d => d.Path == candidate)];
                    if (targets.Count > 0)
                    {
                        break;
                    }
                }

                if (targets.Count == 0 && definitions.Count == 1)
                {
                    targets = [definitions[0]];
                }

                Link(file, styleName.Start, styleName.Length, StyleDisplay(styleName.Kind, styleName.Name, path), $"{StyleDisplay(styleName.Kind, styleName.Name, path)} is defined in {Describe(targets.Select(t => t.Path))}",
                    UsageKind.Reference, targets, "StyleName");
            }

            foreach (ScriptOutline entry in model.Outline)
            {
                (int line, int column) = file.Lines.Position(entry.Start);
                int end = file.Lines.Position(Math.Max(entry.Start, entry.End - 1)).Line;
                file.Outline.Add(new OutlineEntry(entry.Name, entry.Kind, line, column, Math.Max(1, entry.Length), end, entry.Depth, entry.Detail, false));
            }

            foreach ((int start, int end, CodeFoldKind kind, string label, int minimum) in model.Folds)
            {
                file.AddFold(start, end, kind, label, minimum);
            }

            file.Folds.Sort((a, b) => a.StartLine != b.StartLine ? a.StartLine.CompareTo(b.StartLine) : b.EndLine.CompareTo(a.EndLine));
            return file;
        }

        [GeneratedRegex(@"(?:\$\.(?:post|get|getJSON|ajax)|fetch|\burl\s*:)\s*\(?\s*(?<q>['""`])(?<url>[^'""`]+)\k<q>")]
        private static partial Regex AjaxLiteral();

        [GeneratedRegex(@"handler=(?<h>\w+)")]
        private static partial Regex HandlerInUrl();

        [GeneratedRegex(@"getElementById\(\s*['""](?<id>[A-Za-z][\w\-]*)['""]\s*\)")]
        private static partial Regex GetElementById();

        [GeneratedRegex(@"(?:(?<![\w.])\$|\bjQuery|\bquerySelector(?:All)?|\.(?:find|closest|children|parents|parentsUntil|siblings|next|nextAll|prev|prevAll|is|not|filter|has|add)|\.(?:on|off|one|delegate)\(\s*['""][^'""]*['""]\s*,)\s*\(?\s*(?<q>['""])(?<sel>[^'""]*)\k<q>")]
        private static partial Regex SelectorString();

        [GeneratedRegex(@"(?<![\w\-/=""'])(?<k>[#.])(?<n>-?[A-Za-z_][\w\-]*)")]
        private static partial Regex SelectorToken();

        [GeneratedRegex(@"(?:\.(?:addClass|removeClass|toggleClass|hasClass)|classList\.(?:add|remove|toggle|contains)|getElementsByClassName)\(\s*(?<q>['""])(?<cls>[^'""]+)\k<q>")]
        private static partial Regex ClassCall();

        [GeneratedRegex(@"-?[A-Za-z_][\w-]*")]
        private static partial Regex ClassWord();
    }
}
