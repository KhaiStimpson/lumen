using System.Diagnostics;
using Lumen.Domain;
using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>
/// Slicing on a large synthetic repository shaped like a long-lived line-of-business app: many Razor pages and MVC
/// controllers, a service and repository per area, one DbContext naming every entity, shared base classes, helpers and
/// constants named everywhere, page scripts, and tests. The change touches ~130 files across a dozen areas plus the
/// shared files, like a real large PR. Generated in memory; no repository is read.
/// </summary>
public sealed class SliceScaleBenchmark(ITestOutputHelper output)
{
    /// <summary>A mid-sized repository slices well inside the budget, so a regression to quadratic shows.</summary>
    [Fact]
    public void AThousandAreaRepositorySlicesQuickly()
    {
        (Dictionary<string, string> files, List<ChangedFileFacts> facts) = SyntheticRepository.Create(areas: 1000, changedAreas: 12);
        (RepositoryIndex _, LinkGraph _, SliceResult result, (TimeSpan Index, TimeSpan Links, TimeSpan Slice) times) = Run(files, facts);

        Assert.False(result.FellBack, result.FallbackReason);
        Assert.Contains(result.Slices, s => s.Kind == SliceKind.Feature);
        TimeSpan total = times.Index + times.Links + times.Slice;
        output.WriteLine($"{files.Count:N0} files: index {times.Index.TotalSeconds:0.0} s · links {times.Links.TotalSeconds:0.0} s · slices {times.Slice.TotalSeconds:0.0} s");
        Assert.True(total < TimeSpan.FromSeconds(20), $"took {total.TotalSeconds:0.0} s");
    }

    private static (RepositoryIndex Index, LinkGraph Graph, SliceResult Result, (TimeSpan Index, TimeSpan Links, TimeSpan Slice) Times) Run(
        Dictionary<string, string> files,
        List<ChangedFileFacts> facts)
    {
        Stopwatch watch = Stopwatch.StartNew();
        RepositoryIndex index = RepositoryIndex.Build(files);
        TimeSpan indexTime = watch.Elapsed;
        watch.Restart();
        LinkGraph graph = LinkResolver.Build(index);
        TimeSpan linkTime = watch.Elapsed;
        watch.Restart();
        SliceResult result = Slicer.Slice(graph, facts);
        return (index, graph, result, (indexTime, linkTime, watch.Elapsed));
    }
}
