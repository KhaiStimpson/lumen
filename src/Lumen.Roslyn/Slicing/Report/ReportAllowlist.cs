using System.Text.RegularExpressions;

namespace Lumen.Roslyn.Slicing.Report;

/// <summary>
/// What may appear in an anonymized slicing report as it is: names that come from .NET, ASP.NET Core, EF Core, xUnit
/// and web conventions rather than from anyone's code, plus file extensions and folder names every project of this
/// kind uses. Everything else from a repository becomes a pseudonym or is left out. Kept short on purpose: a word only
/// goes here if it can't say anything about whose code it is.
/// </summary>
public static partial class ReportAllowlist
{
    /// <summary>File extensions kept as they are (lower case). Anything else is reported as "other".</summary>
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".cshtml", ".cshtml.cs", ".razor", ".razor.cs", ".designer.cs", ".g.cs",
        ".aspx", ".aspx.cs", ".ascx", ".ascx.cs", ".master", ".master.cs", ".asax", ".asax.cs", ".ashx", ".asmx", ".svc",
        ".js", ".min.js", ".mjs", ".cjs", ".ts", ".d.ts", ".tsx", ".jsx", ".vue", ".map",
        ".css", ".min.css", ".scss", ".sass", ".less",
        ".html", ".htm", ".json", ".xml", ".config", ".resx", ".settings", ".xsd", ".xslt", ".sql",
        ".csproj", ".sln", ".slnx", ".props", ".targets", ".nuspec", ".pubxml", ".editorconfig", ".gitignore", ".gitattributes",
        ".md", ".txt", ".yml", ".yaml", ".ps1", ".sh", ".cmd", ".bat", ".tt", ".lock", ".webmanifest",
        ".png", ".jpg", ".jpeg", ".gif", ".svg", ".ico", ".webp", ".bmp",
        ".woff", ".woff2", ".ttf", ".eot", ".otf", ".pdf",
    };

    /// <summary>Folder names kept as they are: conventions of ASP.NET Core, WebForms and .NET solutions.</summary>
    public static readonly IReadOnlyList<string> FolderNames =
    [
        "src", "test", "tests", "Pages", "Areas", "Shared", "Components", "wwwroot", "js", "css", "scss", "lib", "dist",
        "Views", "Controllers", "Models", "ViewModels", "Services", "Data", "Entities", "Repositories", "Migrations",
        "Infrastructure", "Helpers", "Extensions", "Properties", "App_Code", "App_Start", "App_Data", "Scripts", "Content",
        "Styles", "Partials", "images", "img", "fonts", "Api", "TagHelpers", "ViewComponents", "Filters", "Middleware",
        "Configuration", "Interfaces", "Dtos", "Mapping", "Mappings", "Validators", "Common", "Core", "Domain", "Application",
        "Web", "UnitTests", "IntegrationTests", "Tests", "Fixtures", "Utilities", "Utils", "Constants", "Enums", "Resources",
        "Handlers", "Commands", "Queries", "Options", "Settings", "Logging", "Security", "Authorization", "Identity",
    ];

    /// <summary>File names (without extension) kept as they are: framework conventions.</summary>
    public static readonly IReadOnlyList<string> FileNames =
    [
        "_Layout", "_ViewStart", "_ViewImports", "_ValidationScriptsPartial", "_LoginPartial", "Program", "Startup",
        "Index", "Default", "Error", "appsettings", "appsettings.Development", "appsettings.Production", "launchSettings",
        "libman", "package", "packages", "web", "Web", "Global", "Site", "site", "GlobalUsings", "AssemblyInfo",
        "Directory.Build", "Directory.Packages", "nuget", "tsconfig", "README",
    ];

    /// <summary>Framework names a reader may need (base types, handler verbs, conventions); allowed in the leak check.</summary>
    public static readonly IReadOnlyList<string> FrameworkNames =
    [
        "PageModel", "Controller", "ControllerBase", "ApiController", "DbContext", "IdentityDbContext", "DbSet", "ViewComponent",
        "TagHelper", "BackgroundService", "IHostedService", "IMiddleware", "RequestDelegate", "OnGet", "OnPost", "OnPut",
        "OnDelete", "OnPatch", "Async", "BindProperty", "FromServices", "IEnumerable", "IOptions", "Lazy", "Func", "Fact",
        "Theory", "xUnit", "asp", "src", "include", "section", "Scripts", "page", "handler", "inject", "model", "partial",
    ];

    /// <summary>The leak check's allowlist: names from the lists above, split into tokens, lower case.</summary>
    public static IReadOnlySet<string> Tokens { get; } = BuildTokens();

    /// <summary>The allowlisted spelling of a folder name, or null.</summary>
    public static string? Folder(string segment) => FolderNames.FirstOrDefault(f => f.Equals(segment, StringComparison.OrdinalIgnoreCase));

    /// <summary>The allowlisted spelling of a file name (without extension), or null.</summary>
    public static string? FileName(string stem) => FileNames.FirstOrDefault(f => f.Equals(stem, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A path's extension as the report shows it: compound conventions first (".cshtml.cs", ".min.js"), then the last
    /// one, lower case; "other" for anything off the list, "none" without one.
    /// </summary>
    public static string ExtensionOf(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant();
        foreach (string compound in Extensions.Where(e => e.Count(c => c == '.') > 1).OrderByDescending(e => e.Length))
        {
            if (name.EndsWith(compound, StringComparison.Ordinal) && name.Length > compound.Length)
            {
                return compound;
            }
        }

        int dot = name.LastIndexOf('.');
        if (dot <= 0)
        {
            return dot == 0 && Extensions.Contains(name) ? name : "none";
        }

        string extension = name[dot..];
        return Extensions.Contains(extension) ? extension : "other";
    }

    /// <summary>Identifier-like tokens in a text: letters, digits and underscores, starting with a letter or underscore.</summary>
    public static IEnumerable<string> TokensOf(string text) => Identifier().Matches(text).Select(m => m.Value);

    private static HashSet<string> BuildTokens()
    {
        HashSet<string> tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in FolderNames.Concat(FileNames).Concat(FrameworkNames).Concat(Extensions))
        {
            tokens.UnionWith(TokensOf(name));
        }

        return tokens;
    }

    [GeneratedRegex(@"[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Identifier();
}
