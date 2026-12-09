namespace Lumen.App.ViewModels;

/// <summary>How a member's declaration compares with the base.</summary>
public enum SignatureState
{
    /// <summary>The base side isn't loaded, or several overloads share the name and none matches.</summary>
    Unknown,

    /// <summary>The base has no member of this name and kind in the same type: new here, or renamed.</summary>
    New,

    Unchanged,

    Changed,
}
