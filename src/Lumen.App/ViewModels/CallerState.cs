namespace Lumen.App.ViewModels;

/// <summary>Where a call site stands against this change.</summary>
public enum CallerState
{
    /// <summary>The call's line was added or changed by this change.</summary>
    Changed,

    /// <summary>In a file this change touches, on a line it didn't touch.</summary>
    Unchanged,

    /// <summary>In a file this change doesn't touch.</summary>
    Outside,
}
