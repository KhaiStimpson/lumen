// Extending:
//
// - Go somewhere: NavigateToAsync(SymbolLocation) does everything a jump needs: records history (Alt+Left comes back),
//   opens a changed file the normal way (its slice and reading order stay coherent) or a read-only source view for a
//   file outside the change, makes the line visible (full file when the changes view doesn't show it), notes a
//   definition on a changed line, and asks the view to reveal and select the name. A references panel, go to
//   implementation or Ctrl+T calls it with any SymbolLocation from the engine.
// - Ask about the code under the reader: CurrentSymbolRequest() gives the SymbolAtRequest for the caret (or, with
//   preferPointer, the last pointer position); SymbolRequestAt(path, position) builds one for any file position.
// - The code menu (right-click, Menu key, Shift+F10): add commands to CodeMenuExtensions (Find all references,
//   Go to implementation, Callers…). Each gets the SymbolAtRequest the menu was opened on; they show under a rule,
//   after this part's own commands, with their shortcut.
// - Keys: MainWindow.OnNavigationKey routes F12, Alt+F12, Alt+Left / Alt+Right, Ctrl+K Ctrl+I and the menu keys here.

using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>A command another part adds to the code menu; it runs on the position the menu was opened on.</summary>
public sealed record CodeMenuExtension(string Title, string Shortcut, Func<SymbolAtRequest, Task> Run);
