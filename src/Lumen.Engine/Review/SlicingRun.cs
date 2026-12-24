using Lumen.Code.Slicing.Report;
using Lumen.Domain;

namespace Lumen.Engine.Review;

/// <summary>
/// One slicing run as the anonymized report needs it: the result (fallbacks included) and how long each step took. The
/// index and link graph it was made from are hundreds of megabytes in a large repository, so the report builds its own.
/// </summary>
public sealed record SlicingRun(SliceResult Result, SliceRunTimes Times)
{
    /// <summary>The engine's progress wording for a step → the report's step name.</summary>
    public static string Step(string stage) => stage switch
    {
        "reading the repository" => "Index",
        "linking files" => "Links",
        "grouping changes" => "Slicing",
        _ => "",
    };
}
