namespace Lumen.Domain;

public sealed record MechanicalClassification(bool IsMechanical, string? Reason)
{
    public static readonly MechanicalClassification None = new(false, null);
}
