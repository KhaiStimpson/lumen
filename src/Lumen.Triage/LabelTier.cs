namespace Lumen.Analysis;

/// <summary>How a human labelled a span: where a reviewer should (not) look. Labels only; the app has no tiers.</summary>
public enum LabelTier
{
    Critical,
    WorthALook,
    Skim,
    Skip,
}
