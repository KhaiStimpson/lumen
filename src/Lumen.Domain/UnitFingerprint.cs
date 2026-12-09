namespace Lumen.Domain;

/// <summary>
/// The fingerprint of one unit's normalised changed lines (a file, or "path::Type.Member" in a large file): what a
/// reviewed mark records. Line numbers and surrounding context are not part of it, so a push elsewhere leaves it alone.
/// </summary>
public sealed record UnitFingerprint(string Unit, string Path, string Fingerprint, int OpenLines);
