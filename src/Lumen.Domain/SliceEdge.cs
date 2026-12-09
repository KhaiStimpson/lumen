namespace Lumen.Domain;

/// <summary>
/// A link between two nodes, always with its reason in words. A node is a repository-relative path, or
/// "path::Type.Member" for a member. A possible link is shown and never moves code into a slice.
/// </summary>
public sealed record SliceEdge(string From, string To, string Reason, bool Possible = false);
