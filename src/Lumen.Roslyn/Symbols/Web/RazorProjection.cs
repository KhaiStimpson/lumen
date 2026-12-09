using System.Text;

namespace Lumen.Roslyn.Symbols.Web;

/// <summary>What a mapped piece of a projection was in the view, so a usage found there can say how the view uses it.</summary>
internal enum ProjectionRole
{
    Code,
    Model,
    Inject,
    Using,
    Inherits,
}

/// <summary>A span of generated C# copied from <see cref="Path"/> at <see cref="Original"/>.</summary>
internal readonly record struct ProjectionMapping(int Generated, string Path, int Original, int Length, ProjectionRole Role);

/// <summary>Which base classes a view's projection is written against.</summary>
internal enum RazorFlavor
{
    /// <summary>ASP.NET Core (Razor Pages and MVC views): <c>Microsoft.AspNetCore.Mvc.Razor.RazorPage&lt;T&gt;</c>.</summary>
    AspNetCore,

    /// <summary>ASP.NET MVC 5 on .NET Framework: <c>System.Web.Mvc.WebViewPage&lt;T&gt;</c>.</summary>
    Mvc5,
}

/// <summary>
/// A Razor view as C#. Kelpie Review writes this projection itself instead
/// of loading the SDK's Razor compiler: the compiler's entry points for tag helper discovery and for the generated C#
/// document are internal to <c>Microsoft.CodeAnalysis.Razor.Compiler.dll</c>, change from one SDK release to the next and
/// are bound to the Roslyn version that SDK shipped with, so driving it would break silently on another machine's SDK.
/// The projection is a class per view with the base class and <c>Model</c> type from <c>@model</c> and the
/// <c>_ViewImports</c> chain, <c>@inject</c> properties, usings, <c>@functions</c> members, and a render method holding
/// every code block, control-flow statement and expression in document order; tag helper model expressions become
/// lambdas over the model. Every span copied from a view is mapped back to it, and anything unmapped is never shown.
/// </summary>
internal sealed class RazorProjection
{
    public const string GeneratedFolder = "obj/lumen-razor/";

    private readonly ProjectionMapping[] _byGenerated;

    private RazorProjection(string viewPath, string generatedPath, string text, List<ProjectionMapping> mappings)
    {
        ViewPath = viewPath;
        GeneratedPath = generatedPath;
        Text = text;
        _byGenerated = [.. mappings.OrderBy(m => m.Generated)];
    }

    public string ViewPath { get; }

    /// <summary>"src/Shop.Web/obj/lumen-razor/Pages/Orders/Edit.cshtml.g.cs": never a real file, never shown.</summary>
    public string GeneratedPath { get; }

    public string Text { get; }

    public IReadOnlyList<ProjectionMapping> Mappings => _byGenerated;

    public static bool IsGeneratedPath(string? path) => path is not null && path.Contains("/" + GeneratedFolder, StringComparison.Ordinal) || (path?.StartsWith(GeneratedFolder, StringComparison.Ordinal) ?? false);

    /// <summary>The generated offset for an offset in <paramref name="path"/>; the end of a mapped span counts (a caret after a word).</summary>
    public int? ToGenerated(string path, int original)
    {
        ProjectionMapping? atEnd = null;
        foreach (ProjectionMapping m in _byGenerated)
        {
            if (m.Path != path)
            {
                continue;
            }

            if (original >= m.Original && original < m.Original + m.Length)
            {
                return m.Generated + (original - m.Original);
            }

            if (original == m.Original + m.Length)
            {
                atEnd = m;
            }
        }

        return atEnd is { } end ? end.Generated + end.Length : null;
    }

    /// <summary>Where a generated offset came from, or null when the projection wrote it.</summary>
    public (string Path, int Original, ProjectionRole Role)? ToOriginal(int generated)
    {
        int lo = 0;
        int hi = _byGenerated.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            ProjectionMapping m = _byGenerated[mid];
            if (generated < m.Generated)
            {
                hi = mid - 1;
            }
            else if (generated >= m.Generated + m.Length)
            {
                lo = mid + 1;
            }
            else
            {
                return (m.Path, m.Original + (generated - m.Generated), m.Role);
            }
        }

        return null;
    }

    /// <summary>The source a view's projection is written from: the view, the imports that apply to it and how to write it.</summary>
    public sealed record Input(
        string ViewPath,
        RazorDocument View,
        IReadOnlyList<(string Path, RazorDocument Document)> Imports,
        string Namespace,
        bool IsPage,
        RazorFlavor Flavor,
        string GeneratedPath);

    public static RazorProjection Write(Input input)
    {
        Writer writer = new Writer(input);
        return writer.Write();
    }

    private sealed class Writer(Input input)
    {
        private readonly StringBuilder _text = new();
        private readonly List<ProjectionMapping> _mappings = [];

        public RazorProjection Write()
        {
            RazorDocument view = input.View;
            bool isImports = Path.GetFileName(input.ViewPath).Equals("_ViewImports.cshtml", StringComparison.OrdinalIgnoreCase);
            bool isStart = Path.GetFileName(input.ViewPath).Equals("_ViewStart.cshtml", StringComparison.OrdinalIgnoreCase);
            bool core = input.Flavor == RazorFlavor.AspNetCore;

            Line("// <auto-generated/> Kelpie Review's C# projection of " + input.ViewPath + ", for navigation only.");
            Line("#pragma warning disable");
            Line("#nullable disable");
            Line("namespace " + (input.Namespace.Length > 0 ? input.Namespace : "AspNetCoreGeneratedDocument"));
            Line("{");
            foreach (string name in core
                ? (string[])["System", "System.Collections.Generic", "System.Linq", "System.Threading.Tasks", "Microsoft.AspNetCore.Mvc", "Microsoft.AspNetCore.Mvc.Rendering", "Microsoft.AspNetCore.Mvc.ViewFeatures"]
                : ["System", "System.Collections.Generic", "System.Linq", "System.Web", "System.Web.Helpers", "System.Web.Mvc", "System.Web.Mvc.Ajax", "System.Web.Mvc.Html", "System.Web.Routing"])
            {
                Line("    using " + name + ";");
            }

            // The imports' directives apply first (outermost first), then the view's own.
            List<(string, RazorDocument)> sources = input.Imports.Append((input.ViewPath, view)).ToList();
            foreach ((string path, RazorDocument document) in sources)
            {
                foreach (RazorDirective directive in document.Directives.Where(d => d.Keyword == "using" && d.Parts.Count == 1))
                {
                    Text("    using ");
                    Mapped(path, document, directive.Parts[0], ProjectionRole.Using);
                    Line(";");
                }
            }

            // The innermost @model and @inherits win.
            (string Path, RazorDocument Document, (int Start, int Length) Span)? model = null;
            (string Path, RazorDocument Document, (int Start, int Length) Span)? inherits = null;
            foreach ((string path, RazorDocument document) in sources)
            {
                foreach (RazorDirective directive in document.Directives.Where(d => d.Parts.Count == 1))
                {
                    if (directive.Keyword == "model")
                    {
                        model = (path, document, directive.Parts[0]);
                    }
                    else if (directive.Keyword == "inherits")
                    {
                        inherits = (path, document, directive.Parts[0]);
                    }
                }
            }

            string modelText = model is { } m ? m.Document.Text.Substring(m.Span.Start, m.Span.Length) : core ? "dynamic" : "dynamic";
            foreach ((string path, RazorDocument document) in sources)
            {
                foreach (RazorDirective directive in document.Directives.Where(d => d.Keyword == "attribute" && d.Parts.Count == 1))
                {
                    Text("    ");
                    Mapped(path, document, directive.Parts[0], ProjectionRole.Code);
                    Line("");
                }
            }

            Text("    internal sealed class __LumenView_" + ClassName(input.ViewPath) + " : ");
            bool modelMapped = false;
            if (inherits is { } i)
            {
                Mapped(i.Path, i.Document, i.Span, ProjectionRole.Inherits);
            }
            else if (!core)
            {
                Text("global::System.Web.Mvc.WebViewPage<");
                WriteModel();
                Text(">");
            }
            else if (input.IsPage)
            {
                Text("global::Microsoft.AspNetCore.Mvc.RazorPages.Page");
            }
            else if (isStart)
            {
                Text("global::Microsoft.AspNetCore.Mvc.Razor.RazorPage");
            }
            else
            {
                Text("global::Microsoft.AspNetCore.Mvc.Razor.RazorPage<");
                WriteModel();
                Text(">");
            }

            foreach ((string path, RazorDocument document) in sources)
            {
                foreach (RazorDirective directive in document.Directives.Where(d => d.Keyword == "implements" && d.Parts.Count == 1))
                {
                    Text(", ");
                    Mapped(path, document, directive.Parts[0], ProjectionRole.Inherits);
                }
            }

            Line("");
            Line("    {");
            Line("        private object __o;");
            if (core && !isStart)
            {
                if (input.IsPage || inherits is not null)
                {
                    Text("        public ");
                    if (input.IsPage && inherits is null)
                    {
                        WriteModel();
                    }
                    else
                    {
                        Text(modelText);
                    }

                    Line(" Model => default;");
                    Line("        public global::Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary<" + modelText + "> ViewData => default;");
                }

                Line("        public global::Microsoft.AspNetCore.Mvc.Rendering.IHtmlHelper<" + modelText + "> Html { get; private set; }");
                Line("        public new global::Microsoft.AspNetCore.Mvc.IUrlHelper Url { get; private set; }");
                Line("        public global::Microsoft.AspNetCore.Mvc.ViewFeatures.IModelExpressionProvider ModelExpressionProvider { get; private set; }");
                Line("        public global::Microsoft.AspNetCore.Mvc.Rendering.IJsonHelper Json { get; private set; }");
                Line("        public global::Microsoft.AspNetCore.Mvc.IViewComponentHelper Component { get; private set; }");
                Line("        private void __lumenFor<TResult>(global::System.Linq.Expressions.Expression<global::System.Func<" + (modelText == "dynamic" ? "object" : modelText) + ", TResult>> expression) { }");
            }

            foreach ((string path, RazorDocument document) in sources)
            {
                foreach (RazorDirective directive in document.Directives.Where(d => d.Keyword == "inject" && d.Parts.Count == 2))
                {
                    Text("        public ");
                    Mapped(path, document, directive.Parts[0], ProjectionRole.Inject);
                    Text(" ");
                    Mapped(path, document, directive.Parts[1], ProjectionRole.Inject);
                    Line(" { get; private set; }");
                }
            }

            // @functions and @code: class members.
            WriteCode(input.ViewPath, view, RazorCodePlace.Members, "        ");

            Line(core ? "        public override async global::System.Threading.Tasks.Task ExecuteAsync()" : "        public override void Execute()");
            Line("        {");
            if (!isImports)
            {
                WriteCode(input.ViewPath, view, RazorCodePlace.Body, "            ");
            }

            Line("        }");
            Line("    }");
            Line("}");
            return new RazorProjection(input.ViewPath, input.GeneratedPath, _text.ToString(), _mappings);

            void WriteModel()
            {
                if (model is { } mm && !modelMapped)
                {
                    Mapped(mm.Path, mm.Document, mm.Span, ProjectionRole.Model);
                    modelMapped = true;
                }
                else
                {
                    Text(modelText);
                }
            }
        }

        private void WriteCode(string path, RazorDocument document, RazorCodePlace place, string indent)
        {
            foreach (RazorCode code in document.Code.Where(c => c.Place == place))
            {
                switch (code.Kind)
                {
                    case RazorCodeKind.Chunk:
                        Mapped(path, document, (code.Start, code.Length), ProjectionRole.Code);
                        Line("");
                        break;
                    case RazorCodeKind.Expression:
                        Text(indent + "__o = ");
                        Mapped(path, document, (code.Start, code.Length), ProjectionRole.Code);
                        Line(";");
                        break;
                    case RazorCodeKind.ModelExpression:
                        // asp-for="Input.Email" is __model => __model.Input.Email; "@Model.Input.Email" is used as written.
                        bool written = code.Start > 0 && document.Text[code.Start - 1] is '@' or '(';
                        Text(indent + (written ? "__lumenFor(__model => " : "__lumenFor(__model => __model."));
                        Mapped(path, document, (code.Start, code.Length), ProjectionRole.Code);
                        Line(");");
                        break;
                    case RazorCodeKind.Literal:
                        Line(code.Literal);
                        break;
                }
            }
        }

        private void Text(string value) => _text.Append(value);

        private void Line(string value) => _text.Append(value).Append('\n');

        private void Mapped(string path, RazorDocument document, (int Start, int Length) span, ProjectionRole role)
        {
            if (span.Length <= 0 || span.Start < 0 || span.Start + span.Length > document.Text.Length)
            {
                return;
            }

            _mappings.Add(new ProjectionMapping(_text.Length, path, span.Start, span.Length, role));
            _text.Append(document.Text, span.Start, span.Length);
        }
    }

    private static string ClassName(string path)
    {
        StringBuilder name = new StringBuilder();
        foreach (char c in path)
        {
            name.Append(char.IsAsciiLetterOrDigit(c) ? c : '_');
        }

        return name.ToString();
    }
}
