using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class CheckViewModel(CheckRun check)
{
    public CheckRun Model { get; } = check;

    public string Name => Model.Name;

    public string StateKind => Model.State switch
    {
        CheckState.Success => "success",
        CheckState.Failure => "failure",
        CheckState.Pending => "pending",
        _ => "",
    };

    public string StateLabel => Model.State switch
    {
        CheckState.Success => "Passed",
        CheckState.Failure => Model.Detail is { Length: > 0 } d && d != "FAILURE" ? $"Failed · {Pretty(d)}" : "Failed",
        CheckState.Pending => Model.Detail is { Length: > 0 } p ? Pretty(p) : "Pending",
        CheckState.Skipped => "Skipped",
        CheckState.Cancelled => "Cancelled",
        _ => "Neutral",
    };

    public string DurationLabel
    {
        get
        {
            if (Model.StartedAt is not { } start || Model.CompletedAt is not { } end)
            {
                return "";
            }

            TimeSpan duration = end.ToDateTimeOffset() - start.ToDateTimeOffset();
            return duration.TotalMinutes >= 1
                ? string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalMinutes}m {duration.Seconds}s")
                : string.Create(CultureInfo.InvariantCulture, $"{duration.Seconds}s");
        }
    }

    public string Url => Model.Url;

    public bool HasUrl => Model.Url.Length > 0;

    public string KindLabel => Model.IsStatus ? "Status" : "Check";

    private static string Pretty(string raw) =>
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(raw.Replace('_', ' ').ToLowerInvariant());
}
