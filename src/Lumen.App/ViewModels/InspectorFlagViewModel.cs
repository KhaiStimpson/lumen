using System.Globalization;
using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

public sealed class InspectorFlagViewModel(ProgressFlag flag)
{
    public string KindLabel => FlagViewModel.Label(flag.Kind);

    public string Message => flag.Message;

    /// <summary>"EnrichJob.cs:88".</summary>
    public string Location => string.Create(CultureInfo.InvariantCulture, $"{PathNames.FileName(flag.Path)}:{flag.Line}");

    public string Path => flag.Path;
}
