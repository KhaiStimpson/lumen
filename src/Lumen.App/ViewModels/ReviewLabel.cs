namespace Lumen.App.ViewModels;

/// <summary>What a review comment asks for. Written into the comment's text, so it reads the same on GitHub.</summary>
public enum ReviewLabel
{
    None,
    Nit,
    Question,
    MustFix,
}
