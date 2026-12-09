namespace Lumen.App.ViewModels;

/// <summary>The one line the Dossier leads with: a plain verdict, and the evidence under it.</summary>
public sealed record DossierFinding(FindingKind Kind, string Label, string Text, string Detail)
{
    public bool IsCheck => Kind == FindingKind.Check;

    public bool IsOk => Kind == FindingKind.Ok;

    public bool IsInfo => Kind == FindingKind.Info;
}
