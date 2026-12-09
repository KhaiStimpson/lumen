namespace Lumen.Domain;

/// <summary>Triage is computed once per head commit and triage version, then served from here (like investigations).</summary>
public interface ITriageStore
{
    Task<TriageResult?> FindTriageAsync(ReviewTarget target, string headSha, string version, CancellationToken cancellationToken);

    Task SaveTriageAsync(ReviewTarget target, string headSha, string version, TriageResult result, CancellationToken cancellationToken);
}
