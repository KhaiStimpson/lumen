namespace Lumen.Roslyn.Slicing;

/// <summary>A link with its reason in words. <see cref="To"/> is empty for a possible link whose target is unknown.</summary>
public sealed record Link(string From, string To, EdgeKind Kind, string Reason, int Line = 0)
{
    public bool MakesMembership => Kind is not (EdgeKind.PageLink or EdgeKind.Possible or EdgeKind.SiteWide or EdgeKind.Layout);
}
