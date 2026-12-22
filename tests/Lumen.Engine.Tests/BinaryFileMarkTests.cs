using Lumen.Domain;
using Lumen.Engine.Review;
using Lumen.Triage;

namespace Lumen.Engine.Tests;

public class BinaryFileMarkTests
{
    private static ChangedFile Logo(string head) => Assert.Single(ChangedFiles.FromUnifiedDiff(
        $"diff --git a/logo.png b/logo.png\nindex {new string('1', 40)}..{head} 100644\nBinary files a/logo.png and b/logo.png differ\n"));

    private static string Mark(ChangedFile file) => ReviewAnalysis.Units(
        new PullRequestSnapshot(
            new PullRequestKey(new RepositoryRef("acme", "shop"), 1), "base", "head", "base",
            new PullRequestMetadata("t", "a", "open", false, "main", "f", "https://example", null, DateTimeOffset.UnixEpoch), [file], []),
        null, null, 1000).Values.Single().Fingerprint;

    [Fact]
    public void ANewVersionOfABinaryFileIsUnreadAgain()
    {
        ChangedFile old = Logo(new string('a', 40));
        ChangedFile now = Logo(new string('b', 40));

        Assert.Equal(Mark(old), Mark(Logo(new string('a', 40))));
        Assert.NotEqual(Mark(old), Mark(now));
        Assert.NotEqual(Tracking.Patch(old), Tracking.Patch(now));
    }
}
