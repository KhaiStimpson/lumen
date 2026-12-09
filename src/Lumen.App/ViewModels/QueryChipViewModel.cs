using CommunityToolkit.Mvvm.Input;

namespace Lumen.App.ViewModels;

public sealed partial class QueryChipViewModel(QueryTerm term, Action<QueryChipViewModel> remove)
{
    public QueryTerm Term { get; } = term;

    public string Text => Term.ToString();

    /// <summary>"repo:" or "-author:".</summary>
    public string KeyText => $"{(Term.Negated ? "-" : "")}{Term.Key}:";

    public string ValueText => string.Join(',', Term.Values);

    [RelayCommand]
    public void Remove() => remove(this);
}
