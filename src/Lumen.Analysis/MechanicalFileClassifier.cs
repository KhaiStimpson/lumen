using Lumen.Domain;

namespace Lumen.Analysis;

/// <summary>Claims hunks in files the built-in mechanical rules recognise (generated code, lock files, migrations).</summary>
public sealed class MechanicalFileClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context) =>
        context.File.Mechanical.IsMechanical
            ? new(ChangeClass.Generated, FoldKind.Mechanical, [context.File.Mechanical.Reason ?? "Mechanical file"])
            : null;
}
