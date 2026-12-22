using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

/// <summary>A red flag: a deterministic fact, shown on its line and counted on its slice. Never a score.</summary>
public sealed partial class FlagViewModel(RedFlag flag) : ObservableObject
{
    public RedFlag Model { get; } = flag;

    public string Id => Model.Id;

    public string Path => Model.Path;

    public int Line => Model.Line;

    public bool IsOldSide => Model.Side == DiffSide.Left;

    public string Message => Model.Message;

    public string FileName => PathNames.FileName(Model.Path);

    public string LocationLabel => string.Create(CultureInfo.InvariantCulture, $"{FileName}:{Model.Line}");

    /// <summary>"Antiforgery switched off", "Guard removed"…</summary>
    public string KindLabel => Label(Model.Kind);

    public static string Label(FlagKind kind) => kind switch
    {
        FlagKind.WeakenedTests => "Tests weakened",
        FlagKind.AntiforgeryOff => "Antiforgery switched off",
        FlagKind.AuthorisationLoosened => "Authorisation loosened",
        FlagKind.OverPosting => "Over-posting",
        FlagKind.GuardRemoved => "Guard or validation removed",
        FlagKind.RawOutput => "Raw output",
        FlagKind.RawSql => "Raw SQL",
        FlagKind.QuerySafety => "Query filters bypassed",
        FlagKind.SwallowedErrors => "Error swallowed",
        FlagKind.WarningsSilenced => "Warnings silenced",
        FlagKind.DependenciesAndBuild => "Dependencies and build",
        FlagKind.SecurityConfig => "Security config changed",
        FlagKind.SecretExposed => "Secret in the browser",
        _ => "Flag",
    };

    /// <summary>Since-my-last-look: "New" or "Fixed" (a fixed flag is no longer in the code).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChangeLabel))]
    public partial string ChangeLabel { get; set; } = "";

    public bool HasChangeLabel => ChangeLabel.Length > 0;
}
