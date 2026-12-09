namespace Lumen.Engine.Review;

public sealed record SummaryFlag(Domain.FlagKind Kind, string Message, string Path, int Line);
