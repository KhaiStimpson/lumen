namespace Lumen.Storage;

/// <summary>Used where no secure store exists yet: nothing is stored, so connections that need a secret stay off.</summary>
public sealed class UnavailableSecretStore : ISecretStore
{
    public bool IsAvailable => false;

    public string? Read(string name) => null;

    public void Write(string name, string secret) =>
        throw new PlatformNotSupportedException("No secure credential store is available on this platform yet.");

    public bool Delete(string name) => false;
}
