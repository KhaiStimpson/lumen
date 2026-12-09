namespace Lumen.App.ViewModels;

/// <summary>Three-valued match: a row without an analysis can't answer <c>toread:</c>, <c>touches:</c> or <c>flags:</c>.</summary>
public enum QueryMatch
{
    No,
    Yes,
    Unknown,
}
