namespace Lumen.App.ViewModels;

/// <summary>One run of the hover card's signature, coloured like the code (a <c>Code.Syntax.*</c> token key).</summary>
public sealed record SignatureRun(string Text, string Token);
