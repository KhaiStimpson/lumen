namespace Lumen.Domain;

/// <summary>What the head of a local review is: a branch (committed content) or the working tree, uncommitted changes included.</summary>
public enum LocalHeadKind
{
    Branch,
    WorkingTree,
}
