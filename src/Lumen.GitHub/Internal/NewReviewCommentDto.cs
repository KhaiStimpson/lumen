using System.Text.Json.Serialization;

namespace Lumen.GitHub.Internal;

internal sealed record NewReviewCommentDto(
    string Body,
    string CommitId,
    string Path,
    int Line,
    string Side,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? StartLine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StartSide);
