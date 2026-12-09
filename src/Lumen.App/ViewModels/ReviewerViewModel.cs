using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed class ReviewerViewModel(Reviewer reviewer)
{
    public string Login => reviewer.Login;

    public string Initial => reviewer.Login.Length == 0 ? "?" : reviewer.Login[..1].ToUpperInvariant();

    public string StateLabel => !reviewer.HasVerdict ? (reviewer.IsRequested ? "Requested" : "") : reviewer.Verdict switch
    {
        ReviewVerdict.Approved => "Approved",
        ReviewVerdict.ChangesRequested => "Changes requested",
        ReviewVerdict.Dismissed => "Dismissed",
        _ => "Commented",
    };

    public string StateKind => !reviewer.HasVerdict ? "" : reviewer.Verdict switch
    {
        ReviewVerdict.Approved => "approved",
        ReviewVerdict.ChangesRequested => "changes",
        _ => "",
    };
}
