using System.Security.Cryptography;
using System.Text;
using Lumen.Code.Flags;
using Lumen.Code.Triage;
using Lumen.Domain;
using Lumen.Triage;

namespace Lumen.Engine.Sessions;

/// <summary>
/// Computes a pull request's triage once per head and merge base and serves it from the store afterwards, so reopening a
/// PR is free. Never breaks the review: any failure is logged and the review goes on without triage.
/// </summary>
public sealed partial class TriageRunner(ITriageStore store, ILogger<TriageRunner> logger)
{
    /// <summary>Bump when a classifier changes what it proves, so cached triage from older rules is not reused.</summary>
    public const string ClassifierVersion = "fold/7";

    /// <summary>The cache version includes the classifier, path rules and the diff's merge base.</summary>
    public static string VersionFor(ReviewSettings settings, string mergeBaseSha)
    {
        string rules = string.Join("\n", settings.MechanicalPaths) + "\n\n" + string.Join("\n", settings.SkippedPaths);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rules)))[..12];
        return $"{ClassifierVersion}:{hash}:{mergeBaseSha}";
    }

    public async Task<TriageResult?> RunAsync(
        PullRequestSnapshot snapshot,
        IPullRequestCheckout checkout,
        ReviewSettings settings,
        CancellationToken cancellationToken)
    {
        // Retargeting a PR can change its diff without changing the head commit.
        string version = VersionFor(settings, snapshot.MergeBaseSha);
        try
        {
            if (await store.FindTriageAsync(snapshot.Target, snapshot.HeadSha, version, cancellationToken).ConfigureAwait(false) is { } cached)
            {
                return cached;
            }

            TriageSources sources = await TriageSources.LoadAsync(snapshot, checkout, cancellationToken).ConfigureAwait(false);
            // Red flags read the same sources; a fold never hides one.
            TriageResult result = await Task.Run(() => RedFlags.OpenFlaggedFolds(RoslynTriage.CreatePipeline().Run(snapshot, sources), RedFlags.Detect(snapshot, sources, settings)), cancellationToken).ConfigureAwait(false);
            await store.SaveTriageAsync(snapshot.Target, snapshot.HeadSha, version, result, cancellationToken).ConfigureAwait(false);
            LogTriaged(logger, snapshot.Key, result.Hunks.Count, result.Groups.Count);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogTriageFailed(logger, ex, snapshot.Key);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{PullRequest}: triaged {Hunks} hunks into {Groups} groups")]
    private static partial void LogTriaged(ILogger logger, PullRequestKey pullRequest, int hunks, int groups);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PullRequest}: triage failed; the review continues without it")]
    private static partial void LogTriageFailed(ILogger logger, Exception exception, PullRequestKey pullRequest);
}
