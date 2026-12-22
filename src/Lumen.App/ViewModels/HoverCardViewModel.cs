using System.Globalization;
using Lumen.App.Diff;
using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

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
        List<string> where = new();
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

    private static string FileName(string path) => PathNames.FileName(path);
}
