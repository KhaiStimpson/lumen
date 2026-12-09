namespace Lumen.Analysis;

/// <summary>
/// One proof about a hunk. Return null when the hunk is not provably of this class: any doubt, parse error or
/// partial match is a null, because a false "mechanical" is the worst bug triage can ship.
/// </summary>
public interface IHunkClassifier
{
    HunkVerdict? Classify(HunkContext context);
}
