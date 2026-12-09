using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Lumen.App.ViewModels;

/// <summary>"Mark reviewed" for one slice: says what's still open before it marks, and needs a second press then.</summary>
public sealed partial class MarkReviewedViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(Hint), nameof(HasHint))]
    public partial bool IsArmed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(Hint), nameof(HasHint))]
    public partial int OpenFlags { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label), nameof(Hint), nameof(HasHint))]
    public partial int UnopenedFolds { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    public partial bool IsReviewed { get; set; }

    public bool NeedsConfirmation => OpenFlags + UnopenedFolds > 0;

    public string Label => IsReviewed ? "Reviewed ✓ · undo" : IsArmed ? "Press again to mark reviewed" : "Mark reviewed";

    /// <summary>"3 flags, 2 folds not opened".</summary>
    public string Hint
    {
        get
        {
            List<string> parts = new();
            if (OpenFlags > 0)
            {
                parts.Add(OpenFlags == 1 ? "1 flag" : string.Create(CultureInfo.InvariantCulture, $"{OpenFlags} flags"));
            }

            if (UnopenedFolds > 0)
            {
                parts.Add(UnopenedFolds == 1 ? "1 fold not opened" : string.Create(CultureInfo.InvariantCulture, $"{UnopenedFolds} folds not opened"));
            }

            return string.Join(", ", parts);
        }
    }

    public bool HasHint => !IsReviewed && Hint.Length > 0;
}
