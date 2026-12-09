using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One call site of the member the Dossier is on.</summary>
public sealed partial class DossierCallerViewModel(SymbolUsage usage, string sliceLabel, bool signatureChanged, Func<SymbolLocation, Task> open) : ObservableObject
{
    public SymbolUsage Usage { get; } = usage;

    /// <summary>1-based place in the list: the digit key that peeks at it (1 to 9).</summary>
    public int Number { get; init; }

    public string NumberLabel => Number is > 0 and < 10 ? Number.ToString(CultureInfo.InvariantCulture) : "";

    public bool HasNumber => NumberLabel.Length > 0;

    /// <summary>Whether you've read the caller's file: marked reviewed in its slice or ticked Viewed. Null outside the PR.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReadLabel), nameof(HasReadLabel), nameof(IsUnread), nameof(IsReadNow))]
    public partial bool? IsRead { get; set; }

    /// <summary>"Read" or "Unread"; empty outside the PR, where there is nothing to read.</summary>
    public string ReadLabel => IsRead switch { true => "Read", false => "Unread", null => "" };

    public bool HasReadLabel => IsRead is not null;

    public bool IsUnread => IsRead == false;

    public bool IsReadNow => IsRead == true;

    public SymbolLocation Location => Usage.Location;

    public CallerState State { get; } = DossierAnalysis.StateOf(usage.Location);

    /// <summary>The calling member ("OrderService.SaveAsync(Order)"), or the file when the engine didn't say.</summary>
    public string Caller => Usage.Enclosing.Length > 0 ? Usage.Enclosing : FileName;

    public string FileName => Location.Path[(Location.Path.LastIndexOf('/') + 1)..];

    /// <summary>"Pages/Orders/Edit.cshtml.cs:86 · slice 2", "Jobs/NightlyJob.cs:58 · outside this PR".</summary>
    public string WhereLabel => string.Create(CultureInfo.InvariantCulture, $"{Location.Path}:{Location.Line}")
        + (State == CallerState.Outside ? " · outside this PR" : sliceLabel.Length > 0 ? " · " + sliceLabel : "");

    public string StateLabel => State switch
    {
        CallerState.Changed => "Changed",
        CallerState.Unchanged => "Not changed",
        _ => "Outside PR",
    };

    /// <summary>The call line's text, trimmed, for the tooltip.</summary>
    public string LineText => Location.LineText.Trim();

    /// <summary>Not changed by this PR while the signature changed: the state to look at, so it carries the warning colour.</summary>
    public bool NeedsLook => signatureChanged && State != CallerState.Changed;

    public bool IsChanged => State == CallerState.Changed;

    [RelayCommand]
    public Task OpenAsync() => open(Location);
}
