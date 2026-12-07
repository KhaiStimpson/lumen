namespace Lumen.App.Services;

/// <summary>Saves text to a file the user picks (the window's save dialog in the app, a fake in tests). Local only.</summary>
public interface IReportFileSaver
{
    /// <summary>Asks where to save and writes <paramref name="text"/> there; returns the file's name, or null when cancelled.</summary>
    Task<string?> SaveAsync(string suggestedFileName, string text, CancellationToken cancellationToken);
}
