namespace Lumen.Storage;

/// <summary>The platform credential store. Today only used to delete credentials for removed services.</summary>
public interface ISecretStore
{
    bool IsAvailable { get; }

    string? Read(string name);

    void Write(string name, string secret);

    bool Delete(string name);
}
