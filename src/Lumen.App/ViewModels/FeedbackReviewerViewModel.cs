using System.Globalization;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>A reviewer in the rail and the readiness bar: their verdict and how much of theirs waits on the author.</summary>
public sealed class FeedbackReviewerViewModel(string login, ReviewVerdict? verdict, bool requested, int open, bool isBot)
{
    public string Login { get; } = login;

    public string Initial => Login.Length == 0 ? "?" : Login[..1].ToUpperInvariant();

    public bool IsBot { get; } = isBot;

    /// <summary>They reviewed or commented (rather than only being asked to).</summary>
    public bool HasFeedback { get; init; } = true;

    public int Open { get; } = open;

    public string OpenLabel => Open == 0 ? "settled" : string.Create(CultureInfo.InvariantCulture, $"{Open} open");

    public bool IsChangesRequested => verdict == ReviewVerdict.ChangesRequested;

    public bool IsApproved => verdict == ReviewVerdict.Approved;

    /// <summary>Red in the rail only where their open comments hold the pull request back.</summary>
    public bool IsBlocking => IsChangesRequested && Open > 0;

    public string VerdictText => verdict switch
    {
        ReviewVerdict.Approved => "Approved",
        ReviewVerdict.ChangesRequested => "Changes requested",
        ReviewVerdict.Dismissed => "Dismissed",
        ReviewVerdict.Commented => "Commented",
        _ => requested ? "Requested" : "",
    };

    /// <summary>Commented and Requested read as plain words; the two verdicts get a pill.</summary>
    public bool IsPlainVerdict => !IsApproved && !IsChangesRequested;
}
