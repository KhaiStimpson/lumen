namespace Lumen.App.ViewModels;

public enum FindingKind
{
    /// <summary>Something to look at before approving.</summary>
    Check,

    /// <summary>The evidence says this is consistent.</summary>
    Ok,

    /// <summary>A fact worth knowing, neither good nor bad.</summary>
    Info,
}
