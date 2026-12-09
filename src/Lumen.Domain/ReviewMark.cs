namespace Lumen.Domain;

/// <summary>
/// A reviewed mark on one unit (a file path, or "path::Type.Member" in a large file): the fingerprint of the unit's
/// normalised changed lines when it was marked. A push that changes the unit changes its fingerprint, so the mark
/// stops matching without anyone clearing it.
/// </summary>
public sealed record ReviewMark(string Unit, string Fingerprint, DateTimeOffset At);
