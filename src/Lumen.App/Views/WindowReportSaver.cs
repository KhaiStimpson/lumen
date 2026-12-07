using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Lumen.App.Services;

namespace Lumen.App.Views;

/// <summary>The window's save dialog: the user picks where the report goes; it is written there and nowhere else.</summary>
internal sealed class WindowReportSaver(TopLevel window) : IReportFileSaver
{
    public async Task<string?> SaveAsync(string suggestedFileName, string text, CancellationToken cancellationToken)
    {
        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the anonymized slicing report",
            SuggestedFileName = suggestedFileName,
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        }).ConfigureAwait(true);
        if (file is null)
        {
            return null;
        }

        await using var stream = await file.OpenWriteAsync().ConfigureAwait(true);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(text.AsMemory(), cancellationToken).ConfigureAwait(true);
        return file.Name;
    }
}
