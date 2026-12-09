using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>A command another part adds to the code menu; it runs on the position the menu was opened on.</summary>
public sealed record CodeMenuExtension(string Title, string Shortcut, Func<SymbolAtRequest, Task> Run);
