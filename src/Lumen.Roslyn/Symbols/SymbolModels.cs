namespace Lumen.Roslyn.Symbols;

/// <summary>A symbol's kind, for icons and wording.</summary>
public enum CodeSymbolKind
{
    Unknown,
    Namespace,
    Class,
    Struct,
    Interface,
    Enum,
    Record,
    RecordStruct,
    Delegate,
    Method,
    Constructor,
    Destructor,
    Property,
    Indexer,
    Field,
    Constant,
    Event,
    EnumMember,
    Local,
    Parameter,
    TypeParameter,
    Operator,
    LocalFunction,
    Label,
    RangeVariable,

    /// <summary>A file a link goes to (a partial view, a script, a stylesheet, a layout).</summary>
    File,

    /// <summary>An element of a view (its <c>id</c>), or a tag that uses a tag helper.</summary>
    Element,

    /// <summary>A stylesheet rule, class selector, variable or mixin.</summary>
    StyleRule,

    /// <summary>A Razor <c>@section</c>.</summary>
    Section,
}

/// <summary>
/// A place in the code (docs/code-area.md, "Positions"): a head path, 1-based line, 0-based UTF-16 column, the length
/// of the name there, that line's text, the symbol it is about, and where it stands in the review.
/// </summary>
public sealed record SymbolPlace(
    string Path,
    int Line,
    int Column,
    int Length,
    string LineText,
    string Name,
    CodeSymbolKind Kind,
    string Container,
    bool InChange,
    bool OnChangedLine);

/// <summary>A classified run on one line; <see cref="Modifiers"/> are Roslyn's additive classifications ("static symbol").</summary>
public sealed record ClassifiedRun(int Line, int Column, int Length, string Classification, IReadOnlyList<string> Modifiers);

public enum NavigationTarget
{
    /// <summary>The symbol is declared in the repository: <see cref="NavigableRun.Place"/> is its declaration.</summary>
    Source,

    /// <summary>The symbol comes from a framework or package assembly.</summary>
    Metadata,

    /// <summary>Not a symbol: a link the slicer knows (a partial, a script) with a target and a reason in words.</summary>
    Link,
}

/// <summary>A span that goes somewhere when Ctrl+clicked.</summary>
public sealed record NavigableRun(int Line, int Column, int Length, NavigationTarget Target, SymbolPlace? Place, string Reason, string Assembly, CodeSymbolKind Kind);

/// <summary>A type or member in a file's outline; <see cref="Depth"/> is its nesting (0 for a top-level type).</summary>
public sealed record OutlineEntry(string Name, CodeSymbolKind Kind, int Line, int Column, int Length, int EndLine, int Depth, string Detail, bool Changed);

public enum CodeFoldKind
{
    Block,
    Region,
    Comment,
    Usings,
}

/// <summary>Lines that fold together; <see cref="Label"/> is what a folded range shows.</summary>
public sealed record FoldRun(int StartLine, int EndLine, CodeFoldKind Kind, string Label);

public sealed record FileSemantics(
    string Path,
    string Project,
    IReadOnlyList<ClassifiedRun> Classifications,
    IReadOnlyList<NavigableRun> Navigable,
    IReadOnlyList<OutlineEntry> Outline,
    IReadOnlyList<FoldRun> Folds);

/// <summary>Where a symbol is declared; metadata symbols have an empty path and name their assembly.</summary>
public sealed record DefinitionResult(SymbolPlace Place, bool InMetadata, string Assembly);

public sealed record HoverResult(
    string Signature,
    CodeSymbolKind Kind,
    string KindLabel,
    DocComment Documentation,
    string ContainingType,
    string Namespace,
    string Assembly,
    bool InMetadata,
    IReadOnlyList<SymbolPlace> Definitions)
{
    /// <summary>For a markup link: why it goes where it does, and the first lines of its target.</summary>
    public LinkHover? Link { get; init; }

    /// <summary><see cref="Signature"/> in classified runs (Roslyn's display parts), concatenating to it; empty when unknown.</summary>
    public IReadOnlyList<SignaturePiece> SignatureParts { get; init; } = [];
}

/// <summary>A run of a hover signature and its Roslyn classification name ("class name", "keyword"; empty for spaces).</summary>
public sealed record SignaturePiece(string Text, string Classification);

public enum UsageSearch
{
    References,
    Implementations,
    Callers,
    Bases,
}

public enum UsageKind
{
    Definition,
    Reference,
    Implementation,
    Override,
    Derived,
    Base,
    Call,

    /// <summary>A view renders it: a partial, a view component, a layout or a user control.</summary>
    Render,

    /// <summary>A form, link, redirect or AJAX call reaches it: a page handler or a page.</summary>
    Request,

    /// <summary>A view is typed with it (<c>@model</c>) or injects it (<c>@inject</c>).</summary>
    ViewModel,

    /// <summary>An element or attribute in a view uses this tag helper.</summary>
    TagHelper,

    /// <summary>A script or stylesheet selects it: an element id, a class.</summary>
    Selector,

    /// <summary>A view loads it (<c>&lt;script src&gt;</c>, <c>&lt;link href&gt;</c>) or a script or stylesheet imports it.</summary>
    Load,

    /// <summary>Another markup reference: a <c>class="…"</c> attribute, a page link, a code-behind or master page.</summary>
    Markup,
}

/// <summary>One result of a usage search. <see cref="Enclosing"/> is the member the usage sits in ("OrderService.Save").</summary>
public sealed record Usage(SymbolPlace Place, UsageKind Kind, string Enclosing, bool InMetadata = false, string Assembly = "");

/// <summary>Progress of a usage search: new results since the last report, and documents searched of the total.</summary>
public sealed record UsageProgress(IReadOnlyList<Usage> Found, int Searched, int Total);

/// <summary>A changed member's reference counts: in total, and in files outside the change.</summary>
public sealed record MemberLens(string Name, CodeSymbolKind Kind, int Line, int Column, int Length, string Display, int References, int OutsideChange);
