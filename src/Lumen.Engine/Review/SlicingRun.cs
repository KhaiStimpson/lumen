using Lumen.Domain;
using Lumen.Roslyn.Slicing;
using Lumen.Roslyn.Slicing.Report;

namespace Lumen.Engine.Review;

/// <summary>
/// One slicing run as the anonymized report needs it: the link graph (null when the slices came from the cache), the
/// result (fallbacks included) and how long each step took.
/// </summary>
public sealed record SlicingRun(LinkGraph? Graph, SliceResult Result, SliceRunTimes Times)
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
