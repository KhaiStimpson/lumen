namespace Lumen.Domain;

public static class ChangeClasses
{
    /// <summary>Classes a proof has shown to be mechanical (Ripple call sites included: they only follow another change).</summary>
    public static bool IsMechanical(this ChangeClass value) => value is
        ChangeClass.Formatting or ChangeClass.CommentsOnly or ChangeClass.ImportsOnly or ChangeClass.Rename or
        ChangeClass.Move or ChangeClass.Ripple or ChangeClass.Generated;
}
