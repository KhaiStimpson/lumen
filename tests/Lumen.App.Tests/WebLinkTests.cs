using Lumen.App.Services;

namespace Lumen.App.Tests;

/// <summary>Links from GitHub are opened by the system, which opens far more than web pages: only web addresses pass.</summary>
public sealed class WebLinkTests
{
    [Theory]
    [InlineData("https://github.com/contoso/shop/pull/42")]
    [InlineData("https://ci.contoso.example/builds/1234?tab=log#step-3")]
    [InlineData("http://build.internal.example:8080/job/7")]
    [InlineData("HTTPS://GITHUB.COM/contoso/shop")]
    public void AWebAddressIsOpened(string url)
    {
        Assert.True(WebLink.TryParse(url, out Uri? uri));
        Assert.Equal(new Uri(url), uri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a link")]
    [InlineData("/relative/path")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData(@"\\host.invalid\share\tool.exe")]
    [InlineData("file://host.invalid/share/tool.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("search-ms:query=x")]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("ftp://files.example/tool.exe")]
    [InlineData("\\\\\u202E")]
    [InlineData("https://github.com/contoso/shop/\u202Eexe.txt")]
    [InlineData("https://github.com/contoso/\u2066shop")]
    [InlineData("https://github.com/contoso/\u0000shop")]
    [InlineData("https://github.com/contoso/\u0085shop")]
    [InlineData("\\\\host.invalid/https://x")]
    [InlineData("https://github.com@evil.example/contoso/shop")]
    [InlineData("https://user:secret@contoso.example/")]
    public void AnythingElseIsNot(string? url)
    {
        Assert.False(WebLink.TryParse(url, out Uri? uri));
        Assert.Null(uri);
    }
}
