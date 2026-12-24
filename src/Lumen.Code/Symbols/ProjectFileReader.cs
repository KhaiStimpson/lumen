using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Lumen.Code.Symbols;

/// <summary>Reads project files and the props files around them from the checkout's text, never through MSBuild.</summary>
public static partial class ProjectFileReader
{
    private const int MaxImportDepth = 6;

    // Project files are a pull request's text: every walk over them is bounded, because a stack overflow can't be caught.
    private const int MaxElementDepth = 100;
    private const int MaxChooseDepth = 16;
    private const int MaxConditionDepth = 64;
    private const int MaxPropertyLength = 64 * 1024;

    /// <summary>
    /// Reads <paramref name="projectPath"/>. <paramref name="read"/> returns a repository file's text (null when absent);
    /// <paramref name="exists"/> answers <c>Exists(...)</c> conditions. <paramref name="pick"/> chooses one framework
    /// of several (by default the newest .NET one). <paramref name="props"/> keeps the files around projects parsed, for
    /// a caller that reads many projects of one repository.
    /// </summary>
    public static ProjectFile Read(string projectPath, Func<string, string?> read, Func<string, bool> exists, Func<IReadOnlyList<TargetFramework>, TargetFramework>? pick = null, Dictionary<string, XDocument?>? props = null)
    {
        projectPath = RepoPath.Normalize(projectPath);
        string? text = read(projectPath);
        if (text is null)
        {
            return new ProjectFile { Path = projectPath, Problem = "the project file couldn't be read" };
        }

        XDocument project;
        try
        {
            project = XDocument.Parse(text);
        }
        catch (XmlException ex)
        {
            return new ProjectFile { Path = projectPath, Problem = $"the project file isn't valid XML (line {ex.LineNumber})" };
        }

        if (TooDeep(project))
        {
            return new ProjectFile { Path = projectPath, Problem = "the project file is nested too deeply" };
        }

        string directory = RepoPath.DirectoryOf(projectPath);
        string sdkName = SdkOf(project.Root!);
        bool legacy = sdkName.Length == 0 && (project.Root!.Name.NamespaceName.Contains("msbuild/2003", StringComparison.Ordinal)
            || project.Descendants().Any(e => e.Name.LocalName == "TargetFrameworkVersion"));
        ProjectSdk sdk = legacy ? ProjectSdk.Legacy : SdkKind(sdkName);

        // Pass 1 twice: once to learn the frameworks, once more with the chosen one so conditions on it hold.
        props ??= new Dictionary<string, XDocument?>(StringComparer.OrdinalIgnoreCase);
        Evaluation reader = new(read, exists, props);
        reader.Seed(projectPath, sdk, null);
        reader.Load(projectPath, project, legacy);
        List<TargetFramework> frameworks = FrameworksOf(reader.Properties);
        TargetFramework framework = frameworks.Count switch
        {
            0 => TargetFramework.Unknown,
            1 => frameworks[0],
            _ => (pick ?? PickNewest)(frameworks),
        };

        reader = new Evaluation(read, exists, props);
        reader.Seed(projectPath, sdk, framework);
        reader.Load(projectPath, project, legacy);
        Dictionary<string, string> p = reader.Properties;
        List<(XElement Element, string Directory)> items = reader.Items();

        string Item(XElement e, string name) => reader.Substitute((string?)e.Attribute(name) ?? (string?)e.Elements().FirstOrDefault(c => c.Name.LocalName == name) ?? "");
        IEnumerable<(XElement Element, string Directory)> Of(string kind) => items.Where(i => i.Element.Name.LocalName == kind);

        List<UsingItem> usings = new();
        List<string> removedUsings = new();
        foreach ((XElement element, string _) in Of("Using"))
        {
            if (Item(element, "Remove") is { Length: > 0 } removed)
            {
                removedUsings.Add(removed.Trim());
                continue;
            }

            foreach (string name in Split(Item(element, "Include")))
            {
                usings.Add(new UsingItem(name, Item(element, "Alias").Trim(), Item(element, "Static").Trim().Equals("true", StringComparison.OrdinalIgnoreCase)));
            }
        }

        // Central versions (Directory.Packages.props) and PackageReference Update items give versions to bare references.
        Dictionary<string, string> central = reader.CentralVersions();
        foreach ((XElement element, string _) in Of("PackageReference").Where(i => Item(i.Element, "Update").Length > 0))
        {
            string version = Item(element, "Version");
            if (version.Length > 0)
            {
                central[Item(element, "Update").Trim()] = version;
            }
        }

        List<PackageRequest> packages = new();
        foreach ((XElement element, string _) in Of("PackageReference").Concat(Of("GlobalPackageReference")))
        {
            foreach (string id in Split(Item(element, "Include")))
            {
                string? version = Item(element, "VersionOverride") is { Length: > 0 } over ? over : Item(element, "Version");
                if (version.Length == 0)
                {
                    central.TryGetValue(id, out version);
                }

                packages.Add(new PackageRequest(id, version ?? ""));
            }
        }

        List<string> projectReferences = new();
        foreach ((XElement element, string itemDirectory) in Of("ProjectReference"))
        {
            foreach (string include in Split(Item(element, "Include")))
            {
                if (RepoPath.Combine(itemDirectory, include) is { } resolved)
                {
                    projectReferences.Add(resolved);
                }
            }
        }

        List<string> compileIncludes = new();
        List<string> compileRemoves = new();
        foreach ((XElement element, string itemDirectory) in Of("Compile"))
        {
            compileIncludes.AddRange(Split(Item(element, "Include")).Select(i => RepoPath.Combine(itemDirectory, i)).OfType<string>());
            compileRemoves.AddRange(Split(Item(element, "Remove")).Select(i => RepoPath.Combine(itemDirectory, i)).OfType<string>());
        }

        foreach (string exclude in Split(p.GetValueOrDefault("DefaultItemExcludes") ?? ""))
        {
            if (RepoPath.Combine(directory, exclude) is { } resolved)
            {
                compileRemoves.Add(resolved);
            }
        }

        List<AssemblyReferenceItem> references = new();
        foreach ((XElement element, string itemDirectory) in Of("Reference"))
        {
            string include = Item(element, "Include");
            if (include.Length == 0)
            {
                continue;
            }

            string hint = Item(element, "HintPath");
            references.Add(new AssemblyReferenceItem(include.Split(',')[0].Trim(), hint.Length > 0 ? RepoPath.Combine(itemDirectory, hint) : null));
        }

        List<string> frameworkReferences = Of("FrameworkReference").SelectMany(i => Split(Item(i.Element, "Include"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> visibleTo = Of("InternalsVisibleTo").SelectMany(i => Split(Item(i.Element, "Include"))).Distinct(StringComparer.Ordinal).ToList();
        bool defaultCompile = !legacy && !IsFalse(p.GetValueOrDefault("EnableDefaultCompileItems")) && !IsFalse(p.GetValueOrDefault("EnableDefaultItems"));
        bool implicitUsings = (p.GetValueOrDefault("ImplicitUsings") ?? "").Trim().ToLowerInvariant() is "enable" or "true";

        return new ProjectFile
        {
            Path = projectPath,
            AssemblyName = p.GetValueOrDefault("AssemblyName") is { Length: > 0 } assembly ? assembly.Trim() : System.IO.Path.GetFileNameWithoutExtension(projectPath),
            Sdk = sdk,
            Frameworks = frameworks,
            Framework = framework,
            ImplicitUsings = implicitUsings,
            Usings = usings,
            RemovedUsings = removedUsings,
            ProjectReferences = [.. projectReferences.Distinct(StringComparer.OrdinalIgnoreCase)],
            Packages = [.. packages.DistinctBy(x => x.Id, StringComparer.OrdinalIgnoreCase)],
            FrameworkReferences = frameworkReferences,
            UseWpf = IsTrue(p.GetValueOrDefault("UseWPF")),
            UseWindowsForms = IsTrue(p.GetValueOrDefault("UseWindowsForms")),
            DefineConstants = [.. Split(p.GetValueOrDefault("DefineConstants") ?? "").Where(c => !c.StartsWith("$(", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
            LangVersion = (p.GetValueOrDefault("LangVersion") ?? "").Trim(),
            Nullable = (p.GetValueOrDefault("Nullable") ?? "").Trim(),
            AllowUnsafeBlocks = IsTrue(p.GetValueOrDefault("AllowUnsafeBlocks")),
            OutputType = (p.GetValueOrDefault("OutputType") ?? "").Trim(),
            InternalsVisibleTo = visibleTo,
            DefaultCompileItems = defaultCompile,
            CompileIncludes = compileIncludes,
            CompileRemoves = compileRemoves,
            References = references,
        };
    }

    /// <summary>The newest .NET framework, else the newest .NET Standard, else the newest .NET Framework.</summary>
    public static TargetFramework PickNewest(IReadOnlyList<TargetFramework> frameworks) =>
        frameworks.OrderBy(f => f.Family switch { FrameworkFamily.NetCore => 0, FrameworkFamily.NetStandard => 1, FrameworkFamily.NetFramework => 2, _ => 3 })
            .ThenBy(f => f.Platform.Length > 0 ? 1 : 0)
            .ThenByDescending(f => f.Version)
            .First();

    private static List<TargetFramework> FrameworksOf(IReadOnlyDictionary<string, string> properties)
    {
        string text = properties.GetValueOrDefault("TargetFrameworks") is { Length: > 0 } many ? many
            : properties.GetValueOrDefault("TargetFramework") is { Length: > 0 } one ? one
            : properties.GetValueOrDefault("TargetFrameworkVersion") ?? "";
        return [.. Split(text).Select(TargetFramework.Parse).Where(f => f.IsKnown).Distinct()];
    }

    private static string SdkOf(XElement root)
    {
        if ((string?)root.Attribute("Sdk") is { Length: > 0 } attribute)
        {
            return attribute;
        }

        return root.Elements().Where(e => e.Name.LocalName is "Sdk" or "Import").Select(e => (string?)e.Attribute(e.Name.LocalName == "Sdk" ? "Name" : "Sdk")).FirstOrDefault(s => s is { Length: > 0 }) ?? "";
    }

    private static ProjectSdk SdkKind(string sdk)
    {
        List<string> names = sdk.Split(';').Select(s => s.Split('/')[0].Trim()).ToList();
        bool Has(string name) => names.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        return Has("Microsoft.NET.Sdk.Web") ? ProjectSdk.Web
            : Has("Microsoft.NET.Sdk.BlazorWebAssembly") ? ProjectSdk.BlazorWebAssembly
            : Has("Microsoft.NET.Sdk.Worker") ? ProjectSdk.Worker
            : Has("Microsoft.NET.Sdk.Razor") ? ProjectSdk.Razor
            : ProjectSdk.Plain;
    }

    private static bool TooDeep(XDocument document)
    {
        Stack<(XElement Element, int Depth)> pending = new();
        pending.Push((document.Root!, 1));
        while (pending.Count > 0)
        {
            (XElement element, int depth) = pending.Pop();
            if (depth > MaxElementDepth)
            {
                return true;
            }

            foreach (XElement child in element.Elements())
            {
                pending.Push((child, depth + 1));
            }
        }

        return false;
    }

    internal static IEnumerable<string> Split(string text) =>
        text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(s => s.Length > 0);

    private static bool IsTrue(string? value) => (value ?? "").Trim().Equals("true", StringComparison.OrdinalIgnoreCase);

    private static bool IsFalse(string? value) => (value ?? "").Trim().Equals("false", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\$\(([A-Za-z_][A-Za-z0-9_.\-]*)\)")]
    private static partial Regex PropertyReference();

    /// <summary>One evaluation of a project and the files around it: properties in order, items kept for later.</summary>
    private sealed class Evaluation(Func<string, string?> read, Func<string, bool> exists, Dictionary<string, XDocument?> props)
    {
        private readonly List<(XElement Element, string Directory, string File)> _items = [];
        private readonly HashSet<string> _loaded = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _central = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, string> Properties { get; } = new(StringComparer.OrdinalIgnoreCase);

        private string _currentFile = "";
        private string _projectDirectory = "";

        /// <summary>A directory as MSBuild writes it in a property (with a trailing slash), marked as repository-relative.</summary>
        private static string DirectoryValue(string directory) => RepoPath.RootMarker + "/" + (directory.Length == 0 ? "" : directory + "/");

        /// <summary>
        /// An item as written in this file, with $(MSBuildThisFileDirectory) fixed now: items are read after every file is
        /// loaded, when it would name the project's folder instead.
        /// </summary>
        private XElement Eager(XElement item)
        {
            string here = Properties.GetValueOrDefault("MSBuildThisFileDirectory") ?? "";
            if (!item.DescendantsAndSelf().Any(NamesThisFile))
            {
                return item;
            }

            XElement copy = new(item);
            foreach (XElement node in copy.DescendantsAndSelf())
            {
                foreach (XAttribute attribute in node.Attributes())
                {
                    attribute.Value = attribute.Value.Replace("$(MSBuildThisFileDirectory)", here, StringComparison.Ordinal);
                }

                if (!node.HasElements)
                {
                    node.Value = node.Value.Replace("$(MSBuildThisFileDirectory)", here, StringComparison.Ordinal);
                }
            }

            return copy;
        }

        private static bool NamesThisFile(XElement element) =>
            element.Attributes().Any(a => a.Value.Contains("$(MSBuildThisFile", StringComparison.Ordinal))
                || (!element.HasElements && element.Value.Contains("$(MSBuildThisFile", StringComparison.Ordinal));

        public void Seed(string projectPath, ProjectSdk sdk, TargetFramework? framework)
        {
            string directory = RepoPath.DirectoryOf(projectPath);
            Properties["Configuration"] = "Debug";
            Properties["Platform"] = "AnyCPU";
            Properties["MSBuildProjectName"] = Path.GetFileNameWithoutExtension(projectPath);
            Properties["MSBuildProjectFile"] = Path.GetFileName(projectPath);
            Properties["MSBuildProjectDirectory"] = RepoPath.RootMarker + (directory.Length == 0 ? "" : "/" + directory);
            Properties["ProjectDir"] = DirectoryValue(directory);
            Properties["DefineConstants"] = "TRACE;DEBUG";
            if (sdk == ProjectSdk.Legacy)
            {
                Properties["EnableDefaultCompileItems"] = "false";
            }

            if (framework is { IsKnown: true })
            {
                Properties["TargetFramework"] = framework.Moniker;
                Properties["TargetFrameworkIdentifier"] = framework.Family switch
                {
                    FrameworkFamily.NetCore => ".NETCoreApp",
                    FrameworkFamily.NetStandard => ".NETStandard",
                    _ => ".NETFramework",
                };
                Properties["TargetFrameworkVersion"] = "v" + framework.Version.ToString(2);
            }
        }

        public void Load(string projectPath, XDocument project, bool legacy)
        {
            string directory = RepoPath.DirectoryOf(projectPath);
            _projectDirectory = directory;

            // Every Directory.Build.props above the project, outermost first, so the nearest one wins.
            foreach (string props in Above(directory, "Directory.Build.props").Reverse())
            {
                LoadFile(props, 0);
            }

            foreach (string props in Above(directory, "Directory.Packages.props").Reverse())
            {
                LoadFile(props, 0);
            }

            _currentFile = projectPath;
            Properties["MSBuildThisFileDirectory"] = DirectoryValue(directory);
            _loaded.Add(projectPath);
            Walk(project.Root!, directory, 0, 0);

            foreach (string targets in Above(directory, "Directory.Build.targets").Reverse())
            {
                LoadFile(targets, 0);
            }

            if (legacy)
            {
                Properties.TryAdd("TargetFrameworkVersion", "v4.0");
            }
        }

        public Dictionary<string, string> CentralVersions() => new(_central, StringComparer.OrdinalIgnoreCase);

        /// <summary>Items whose conditions hold, with the directory their paths are relative to.</summary>
        public List<(XElement Element, string Directory)> Items() =>
            [.. _items.Where(i => Holds((string?)i.Element.Attribute("Condition"))).Select(i => (i.Element, i.Directory))];

        private IEnumerable<string> Above(string directory, string fileName)
        {
            string dir = directory;
            while (true)
            {
                string candidate = dir.Length == 0 ? fileName : dir + "/" + fileName;
                if (exists(candidate))
                {
                    yield return candidate;
                }

                if (dir.Length == 0)
                {
                    yield break;
                }

                dir = RepoPath.DirectoryOf(dir);
            }
        }

        private void LoadFile(string path, int depth)
        {
            if (depth > MaxImportDepth || !_loaded.Add(path) || Parsed(path) is not { } document)
            {
                return;
            }

            string previousFile = _currentFile;
            string previousDirectory = Properties.GetValueOrDefault("MSBuildThisFileDirectory") ?? "";
            string directory = RepoPath.DirectoryOf(path);
            _currentFile = path;
            Properties["MSBuildThisFileDirectory"] = DirectoryValue(directory);
            Walk(document.Root!, directory, depth, 0);
            _currentFile = previousFile;
            Properties["MSBuildThisFileDirectory"] = previousDirectory;
        }

        /// <summary>A file around the project as XML, shared and never changed; null when it is absent or can't be read safely.</summary>
        private XDocument? Parsed(string path)
        {
            if (props.TryGetValue(path, out XDocument? document))
            {
                return document;
            }

            if (read(path) is { } text)
            {
                try
                {
                    document = XDocument.Parse(text);
                }
                catch (XmlException)
                {
                    // Left out, as an absent file is.
                }
            }

            document = document is not null && TooDeep(document) ? null : document;
            props[path] = document;
            return document;
        }

        private void Walk(XElement root, string directory, int depth, int nesting)
        {
            foreach (XElement element in root.Elements())
            {
                if (!Holds((string?)element.Attribute("Condition")))
                {
                    continue;
                }

                switch (element.Name.LocalName)
                {
                    case "PropertyGroup":
                        foreach (XElement property in element.Elements().Where(e => Holds((string?)e.Attribute("Condition"))))
                        {
                            Properties[property.Name.LocalName] = Substitute(property.Value);
                        }

                        break;
                    case "ItemGroup":
                        foreach (XElement item in element.Elements())
                        {
                            if (item.Name.LocalName == "PackageVersion" && Holds((string?)item.Attribute("Condition")))
                            {
                                string version = Substitute((string?)item.Attribute("Version") ?? (string?)item.Elements().FirstOrDefault(c => c.Name.LocalName == "Version") ?? "");
                                foreach (string id in Split(Substitute((string?)item.Attribute("Include") ?? "")))
                                {
                                    _central[id] = version;
                                }

                                continue;
                            }

                            // MSBuild resolves item paths against the project's folder, whichever file declares them.
                            _items.Add((Eager(item), _projectDirectory, _currentFile));
                        }

                        break;
                    case "Import":
                        // Only files from the repository: SDK and NuGet targets are never read.
                        if ((string?)element.Attribute("Sdk") is null && Substitute((string?)element.Attribute("Project") ?? "") is { Length: > 0 } import
                            && !import.Contains('*', StringComparison.Ordinal) && RepoPath.Combine(directory, import) is { } imported)
                        {
                            LoadFile(imported, depth + 1);
                        }

                        break;
                    case "Choose":
                        XElement? when = element.Elements().FirstOrDefault(e => e.Name.LocalName == "When" && Holds((string?)e.Attribute("Condition")))
                            ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == "Otherwise");
                        if (when is not null && nesting < MaxChooseDepth)
                        {
                            Walk(when, directory, depth, nesting + 1);
                        }

                        break;
                }
            }
        }

        /// <summary>Replaces $(Name) references; a value is cut at <see cref="MaxPropertyLength"/> so self-references can't double it without end.</summary>
        public string Substitute(string text)
        {
            if (!text.Contains("$(", StringComparison.Ordinal))
            {
                return Capped(text.Trim());
            }

            int budget = Math.Max(0, MaxPropertyLength - text.Length);
            string substituted = PropertyReference().Replace(text, m =>
            {
                string value = Properties.GetValueOrDefault(m.Groups[1].Value) ?? "";
                value = value.Length > budget ? value[..budget] : value;
                budget -= value.Length;
                return value;
            });
            return Capped(substituted.Trim());
        }

        private static string Capped(string value) => value.Length > MaxPropertyLength ? value[..MaxPropertyLength] : value;

        /// <summary>Simple comparisons, Exists(), and/or/! and parentheses; anything else counts as true.</summary>
        public bool Holds(string? condition)
        {
            if (string.IsNullOrWhiteSpace(condition))
            {
                return true;
            }

            if (condition.Contains("$([", StringComparison.Ordinal) || condition.Contains("@(", StringComparison.Ordinal) || condition.Contains("%(", StringComparison.Ordinal))
            {
                return true;
            }

            try
            {
                // A path that leaves the repository doesn't exist, as far as a pull request's conditions can tell.
                ConditionParser parser = new(Substitute(condition), path => RepoPath.Combine(RepoPath.DirectoryOf(_currentFile), path) is { } inRepository && exists(inRepository));
                return parser.Parse() ?? true;
            }
            catch (FormatException)
            {
                return true;
            }
        }
    }

    /// <summary>A small parser for MSBuild conditions after properties are substituted.</summary>
    private sealed class ConditionParser(string text, Func<string, bool> exists)
    {
        private int _at;

        public bool? Parse()
        {
            bool value = Or(0);
            Skip();
            return _at == text.Length ? value : null;
        }

        private bool Or(int depth)
        {
            bool value = And(depth);
            while (Keyword("or"))
            {
                bool right = And(depth);
                value = value || right;
            }

            return value;
        }

        private bool And(int depth)
        {
            bool value = Unary(depth);
            while (Keyword("and"))
            {
                bool right = Unary(depth);
                value = value && right;
            }

            return value;
        }

        /// <summary>Too deep a nesting of ! and parentheses is unparseable, like any other condition this parser can't read.</summary>
        private bool Unary(int depth)
        {
            if (depth > MaxConditionDepth)
            {
                throw new FormatException();
            }

            Skip();
            if (Peek('!') && !(_at + 1 < text.Length && text[_at + 1] == '='))
            {
                _at++;
                return !Unary(depth + 1);
            }

            if (Peek('('))
            {
                _at++;
                bool inner = Or(depth + 1);
                Expect(')');
                return inner;
            }

            string left = Operand();
            Skip();
            foreach (string op in new[] { "==", "!=", "<=", ">=", "<", ">" })
            {
                if (string.CompareOrdinal(text, _at, op, 0, op.Length) == 0)
                {
                    _at += op.Length;
                    string right = Operand();
                    return op switch
                    {
                        "==" => string.Equals(left, right, StringComparison.OrdinalIgnoreCase),
                        "!=" => !string.Equals(left, right, StringComparison.OrdinalIgnoreCase),
                        _ => Compare(left, right, op),
                    };
                }
            }

            return left.Equals("true", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Compare(string left, string right, string op)
        {
            if (!Version.TryParse(Pad(left), out Version? l) || !Version.TryParse(Pad(right), out Version? r))
            {
                throw new FormatException();
            }

            return op switch
            {
                "<" => l < r,
                ">" => l > r,
                "<=" => l <= r,
                _ => l >= r,
            };
        }

        private static string Pad(string value) => value.TrimStart('v').Contains('.', StringComparison.Ordinal) ? value.TrimStart('v') : value.TrimStart('v') + ".0";

        private string Operand()
        {
            Skip();
            if (Peek('\''))
            {
                int end = text.IndexOf('\'', _at + 1);
                if (end < 0)
                {
                    throw new FormatException();
                }

                string value = text[(_at + 1)..end];
                _at = end + 1;
                return value;
            }

            if (string.Compare(text, _at, "Exists", 0, 6, StringComparison.OrdinalIgnoreCase) == 0)
            {
                _at += 6;
                Expect('(');
                string path = Operand();
                Expect(')');
                return exists(path.Replace('\\', '/')) ? "true" : "false";
            }

            int start = _at;
            while (_at < text.Length && (char.IsLetterOrDigit(text[_at]) || text[_at] is '.' or '_' or '-'))
            {
                _at++;
            }

            if (start == _at)
            {
                throw new FormatException();
            }

            return text[start.._at];
        }

        private bool Keyword(string word)
        {
            Skip();
            if (string.Compare(text, _at, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (_at + word.Length == text.Length || !char.IsLetterOrDigit(text[_at + word.Length])))
            {
                _at += word.Length;
                return true;
            }

            return false;
        }

        private void Expect(char c)
        {
            Skip();
            if (!Peek(c))
            {
                throw new FormatException();
            }

            _at++;
        }

        private bool Peek(char c) => _at < text.Length && text[_at] == c;

        private void Skip()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at]))
            {
                _at++;
            }
        }
    }
}
