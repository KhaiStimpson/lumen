namespace Lumen.Code.Slicing;

/// <summary>A React Router route that shows a page: <c>&lt;Route path element&gt;</c>, or an object given to <c>createBrowserRouter</c>.</summary>
/// <param name="Path">The full path, those of the routes around it included: "/orders/:id".</param>
/// <param name="Components">What it shows, without what is only wrapped around it (<c>RequireAuth</c>, <c>Suspense</c>).</param>
/// <param name="Module">For <c>lazy: () => import('./OrdersPage')</c>: the module.</param>
internal sealed record ScriptRoute(string Path, IReadOnlyList<string> Components, string? Module, int StartLine, int EndLine);
