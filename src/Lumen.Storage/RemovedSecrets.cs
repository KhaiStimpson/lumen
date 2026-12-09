namespace Lumen.Storage;

/// <summary>
/// Credentials Kelpie Review once stored for services Kelpie Review no longer uses (OpenRouter for JEV, Cloudflare for the
/// walkthrough). Deleted on engine start so nothing is left behind in Windows Credential Manager.
/// </summary>
public static class RemovedSecrets
{
    public static IReadOnlyList<string> Names { get; } =
    [
        "Lumen/OpenRouter",
        "Lumen/Cloudflare/AccountId",
        "Lumen/Cloudflare/ApiToken",
    ];

    /// <summary>Deletes every removed credential that is still stored; returns how many were. Never throws.</summary>
    public static int DeleteAll(ISecretStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (!store.IsAvailable)
        {
            return 0;
        }

        int deleted = 0;
        foreach (string name in Names)
        {
            try
            {
                if (store.Delete(name))
                {
                    deleted++;
                }
            }
#pragma warning disable CA1031 // The secret store is a platform keychain with no common exception type; best-effort clean-up.
            catch (Exception)
#pragma warning restore CA1031
            {
                // Best effort: a credential that can't be deleted now is tried again next start.
            }
        }

        return deleted;
    }
}
