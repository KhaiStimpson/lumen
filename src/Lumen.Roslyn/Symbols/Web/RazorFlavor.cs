namespace Lumen.Roslyn.Symbols.Web;

/// <summary>Which base classes a view's projection is written against.</summary>
internal enum RazorFlavor
{
    /// <summary>ASP.NET Core (Razor Pages and MVC views): <c>Microsoft.AspNetCore.Mvc.Razor.RazorPage&lt;T&gt;</c>.</summary>
    AspNetCore,

    /// <summary>ASP.NET MVC 5 on .NET Framework: <c>System.Web.Mvc.WebViewPage&lt;T&gt;</c>.</summary>
    Mvc5,
}
