namespace Lumen.Storage;

/// <summary>The platform credential store, used only to delete credentials of services the app no longer uses.</summary>
public interface ISecretStore
{
    bool IsAvailable { get; }

    string? Read(string name);

    void Write(string name, string secret);

    bool Delete(string name);
}
