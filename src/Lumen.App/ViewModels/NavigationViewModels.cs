using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;
using Lumen.App.Diff.Symbols;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>A file at head (or base) shown read-only in the centre because it is not part of the change.</summary>
public sealed record SourceView(string Path, LineSide Side, string Text)
{
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    public string Directory => Path.LastIndexOf('/') is var slash and > 0 ? Path[..slash] : "";
}

/// <summary>One row of a code list (the code menu, the definition picker).</summary>
public sealed partial class CodeListItem(string title, string detail, string shortcut, bool isEnabled, Func<Task> run) : ObservableObject
{
    public string Title { get; } = title;

    public string Detail { get; } = detail;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>The key that does the same without the list ("F12").</summary>
    public string Shortcut { get; } = shortcut;

    public bool HasShortcut => Shortcut.Length > 0;

    public bool IsEnabled { get; } = isEnabled;

    /// <summary>A rule above this row (the next part's commands sit below one).</summary>
    public bool SeparatorBefore { get; init; }

    /// <summary>"changed in this change" and the like, written next to the title.</summary>
    public string Tag { get; init; } = "";

    public bool HasTag => Tag.Length > 0;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public Task RunAsync() => run();
}

/// <summary>A small keyboard-driven list near the code: arrows move, Enter runs, Esc closes.</summary>
public sealed partial class CodeListViewModel : ObservableObject
{
    private readonly Action<CodeListViewModel> _close;

    public CodeListViewModel(string title, IEnumerable<CodeListItem> items, Action<CodeListViewModel> close)
    {
        Title = title;
        _close = close;
        foreach (CodeListItem item in items)
        {
            Items.Add(item);
        }

        Select(Items.FirstOrDefault(i => i.IsEnabled));
    }

    public string Title { get; }

    public bool HasTitle => Title.Length > 0;

    public ObservableCollection<CodeListItem> Items { get; } = [];

    [ObservableProperty]
    public partial CodeListItem? Selected { get; private set; }

    public void Move(int delta)
    {
        List<CodeListItem> enabled = Items.Where(i => i.IsEnabled).ToList();
        if (enabled.Count == 0)
        {
            return;
        }

        int index = Selected is null ? -1 : enabled.IndexOf(Selected);
        Select(enabled[((index + delta) % enabled.Count + enabled.Count) % enabled.Count]);
    }

    private void Select(CodeListItem? item)
    {
        Selected?.IsSelected = false;
        Selected = item;
        item?.IsSelected = true;
    }

    /// <summary>Runs a row (the selected one by default), closing the list first.</summary>
    [RelayCommand]
    public async Task RunAsync(CodeListItem? item)
    {
        item ??= Selected;
        if (item is not { IsEnabled: true })
        {
            return;
        }

        _close(this);
        await item.RunAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public void Close() => _close(this);
}

/// <summary>One run of the hover card's signature, coloured like the code (a <c>Code.Syntax.*</c> token key).</summary>
public sealed record SignatureRun(string Text, string Token);

/// <summary>
/// The hover card: the signature in semantic colours, its kind, the doc comment
/// (summary, parameters, returns), where it lives and whether it is declared in this change.
/// </summary>
public sealed class HoverCardViewModel
{
    public HoverCardViewModel(SymbolHover hover, SymbolPointer at)
    {
        At = at;
        Signature = hover.SignatureParts.Count > 0 ? SignatureColours.FromParts(hover.SignatureParts) : SignatureColours.Runs(hover.Signature, hover.Kind);
        SignatureText = hover.Signature;
        LinkReason = hover.LinkReason.Trim();
        Preview = hover.Preview.TrimEnd();
        KindLabel = hover.KindLabel;
        Summary = hover.Summary.Trim();
        Parameters = [.. hover.Parameters.Where(p => p.Text.Length > 0).Select(p => new HoverParameterLine(p.Name, p.Text.Trim()))];
        TypeParameters = [.. hover.TypeParameters.Where(p => p.Text.Length > 0).Select(p => new HoverParameterLine(p.Name, p.Text.Trim()))];
        Returns = hover.Returns.Trim();
        Remarks = hover.Remarks.Trim();
        List<string> where = new List<string>();
        if (hover.ContainingType.Length > 0)
        {
            where.Add($"in {hover.ContainingType}");
        }
        else if (hover.Namespace.Length > 0)
        {
            where.Add($"namespace {hover.Namespace}");
        }

        if (hover.InMetadata && hover.Assembly.Length > 0)
        {
            where.Add($"from {hover.Assembly}");
        }

        Location = string.Join(" · ", where);
        SymbolLocation? declared = hover.Definitions.FirstOrDefault();
        (Change, IsInChange) = hover.InMetadata
            ? ("Framework or package: no source in this repository", false)
            : declared is null ? ("", false)
            : declared.OnChangedLine ? (string.Create(CultureInfo.InvariantCulture, $"Declared in this change, on a changed line ({FileName(declared.Path)}:{declared.Line})"), true)
            : declared.InChange ? (string.Create(CultureInfo.InvariantCulture, $"Declared in a changed file, on an unchanged line ({FileName(declared.Path)}:{declared.Line})"), true)
            : (string.Create(CultureInfo.InvariantCulture, $"Declared outside this change ({FileName(declared.Path)}:{declared.Line})"), false);
    }

    public SymbolPointer At { get; }

    public IReadOnlyList<SignatureRun> Signature { get; }

    public string SignatureText { get; }

    public string KindLabel { get; }

    public bool HasKind => KindLabel.Length > 0;

    /// <summary>A markup link's reason in words ("`Edit.cshtml` posts to handler `Save` on page `Orders/Edit`").</summary>
    public string LinkReason { get; }

    public bool HasLinkReason => LinkReason.Length > 0;

    /// <summary>The first lines of a link's target (or of a script or stylesheet declaration).</summary>
    public string Preview { get; }

    public bool HasPreview => Preview.Length > 0;

    public string Summary { get; }

    public bool HasSummary => Summary.Length > 0;

    public IReadOnlyList<HoverParameterLine> Parameters { get; }

    public IReadOnlyList<HoverParameterLine> TypeParameters { get; }

    public bool HasParameters => Parameters.Count > 0 || TypeParameters.Count > 0;

    public string Returns { get; }

    public bool HasReturns => Returns.Length > 0;

    public string Remarks { get; }

    public bool HasRemarks => Remarks.Length > 0;

    public string Location { get; }

    public bool HasLocation => Location.Length > 0;

    /// <summary>Whether (and where) it is declared in this change, in words.</summary>
    public string Change { get; }

    public bool HasChange => Change.Length > 0;

    public bool IsInChange { get; }

    private static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];
}

public sealed record HoverParameterLine(string Name, string Text);

/// <summary>
/// Peek definition (Alt+F12): the definition's file in a small read-only editor under the line it was asked from, with
/// a header naming the symbol, its place and whether it is changed in this change.
/// </summary>
public sealed partial class PeekViewModel(PullRequestViewModel owner, SymbolLocation target, LineSide anchorSide, int anchorLine, DiffDocument document, CodeSymbols symbols, int otherDefinitions) : ObservableObject
{
    public const string CardId = "peek:definition";

    public SymbolLocation Target { get; } = target;

    /// <summary>The line of the shown file the card sits under.</summary>
    public LineSide AnchorSide { get; } = anchorSide;

    public int AnchorLine { get; } = anchorLine;

    public DiffDocument Document { get; } = document;

    public CodeSymbols Symbols { get; } = symbols;

    public string Title => Target.SymbolName.Length > 0 ? Target.SymbolName : Target.Path;

    public string PlaceLabel => string.Create(CultureInfo.InvariantCulture, $"{Target.Path}:{Target.Line}");

    public bool IsChanged => Target.OnChangedLine;

    public string ChangeLabel => Target.OnChangedLine ? "Changed in this change" : Target.InChange ? "In a changed file" : "Not part of this change";

    /// <summary>"+1 more definition (F12 to choose)" when there are several.</summary>
    public string OthersLabel => otherDefinitions switch
    {
        0 => "",
        1 => "+1 more definition (F12 to choose)",
        _ => string.Create(CultureInfo.InvariantCulture, $"+{otherDefinitions} more definitions (F12 to choose)"),
    };

    public bool HasOthers => otherDefinitions > 0;

    /// <summary>The document line to show and select in the small editor.</summary>
    public int TargetDocumentLine => Document.DocumentLineFor(Target.Side == CodeSide.Base ? LineSide.Left : LineSide.Right, Target.Line) ?? 1;

    [RelayCommand]
    public Task OpenAsync() => owner.OpenPeekedDefinitionAsync();

    [RelayCommand]
    public void Close() => owner.ClosePeek();
}

/// <summary>Colours a C# display signature by its words: keywords, the symbol's own name, types and parameter names.</summary>
public static class SignatureColours
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "async", "bool", "byte", "char", "class", "const", "decimal", "delegate", "double", "enum", "event", "explicit",
        "extern", "false", "float", "implicit", "in", "int", "interface", "internal", "long", "namespace", "new", "null", "object",
        "operator", "out", "override", "params", "private", "protected", "public", "readonly", "record", "ref", "sbyte", "sealed",
        "short", "static", "string", "struct", "this", "true", "uint", "ulong", "ushort", "virtual", "void", "volatile", "dynamic",
        "var", "default", "required", "init", "get", "set", "scoped", "nint", "nuint", "unmanaged", "notnull", "where",
    };

    /// <summary>The engine's classified signature (Roslyn display parts), each run in its classification's colour.</summary>
    public static IReadOnlyList<SignatureRun> FromParts(IEnumerable<SignaturePart> parts) =>
        Merge([.. parts.Select(p => new SignatureRun(p.Text, p.Classification.Length == 0 ? SyntaxToken.Punctuation : SyntaxToken.For(p.Classification) ?? SyntaxToken.Text))]);

    /// <summary>A guess from the words, for a signature the engine sent without parts.</summary>
    public static IReadOnlyList<SignatureRun> Runs(string signature, CodeSymbolKind kind)
    {
        List<SignatureRun> runs = new List<SignatureRun>();
        int depth = 0;
        int i = 0;
        while (i < signature.Length)
        {
            char c = signature[i];
            if (char.IsLetter(c) || c is '_' or '@')
            {
                int start = i;
                while (i < signature.Length && (char.IsLetterOrDigit(signature[i]) || signature[i] is '_' or '@'))
                {
                    i++;
                }

                string word = signature[start..i];
                char? next = NextNonSpace(signature, i);
                string token;
                if (Keywords.Contains(word))
                {
                    token = SyntaxToken.Keyword;
                }
                else if (depth > 0 && next is ',' or ')' or '=' or ']')
                {
                    token = SyntaxToken.Parameter;
                }
                else if (next is '(' && depth == 0)
                {
                    token = SyntaxToken.Method;
                }
                else if (next == '.' || (i < signature.Length && signature[i] == '.'))
                {
                    token = SyntaxToken.Namespace;
                }
                else if (depth == 0 && next is null or '{' && start > 0)
                {
                    token = SyntaxToken.For(kind);
                }
                else
                {
                    token = char.IsUpper(word[0]) ? SyntaxToken.Type : SyntaxToken.Text;
                }

                runs.Add(new SignatureRun(word, token));
                continue;
            }

            depth += c is '(' or '[' ? 1 : c is ')' or ']' ? -1 : 0;
            int punctuation = i;
            while (i < signature.Length && !(char.IsLetter(signature[i]) || signature[i] is '_' or '@'))
            {
                depth += i > punctuation && signature[i] is '(' or '[' ? 1 : i > punctuation && signature[i] is ')' or ']' ? -1 : 0;
                i++;
            }

            string text = signature[punctuation..i];
            runs.Add(new SignatureRun(text, text.Any(char.IsDigit) ? SyntaxToken.Number : SyntaxToken.Punctuation));
        }

        return Merge(runs);
    }

    private static char? NextNonSpace(string text, int from)
    {
        for (int i = from; i < text.Length; i++)
        {
            if (!char.IsWhiteSpace(text[i]) && text[i] != '<' && text[i] != '>' && text[i] != '?')
            {
                return text[i];
            }

            if (text[i] is '<' or '>')
            {
                return text[i];
            }
        }

        return null;
    }

    private static List<SignatureRun> Merge(List<SignatureRun> runs)
    {
        List<SignatureRun> merged = new List<SignatureRun>();
        foreach (SignatureRun run in runs)
        {
            if (merged.Count > 0 && merged[^1].Token == run.Token)
            {
                merged[^1] = merged[^1] with { Text = merged[^1].Text + run.Text };
            }
            else
            {
                merged.Add(run);
            }
        }

        return merged;
    }
}
