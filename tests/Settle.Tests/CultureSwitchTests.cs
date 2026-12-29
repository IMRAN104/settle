using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Settle.Web.Localization;
using Xunit;

namespace Settle.Tests;

public sealed class CultureSwitchTests
{
    private static async Task<CultureInfo> CultureFor(string? cookie)
    {
        CultureInfo? seen = null;
        var middleware = new RequestLocalizationMiddleware(_ =>
        {
            seen = CultureInfo.CurrentUICulture;
            Assert.Equal(seen, CultureInfo.CurrentCulture);
            return Task.CompletedTask;
        }, Options.Create(Languages.RequestOptions()), NullLoggerFactory.Instance);
        var context = new DefaultHttpContext();
        if (cookie is not null)
            context.Request.Headers.Cookie = $"{CookieRequestCultureProvider.DefaultCookieName}={Uri.EscapeDataString(cookie)}";
        context.Request.Headers.AcceptLanguage = "bn-BD,bn;q=0.9";
        await middleware.Invoke(context);
        return seen!;
    }

    [Theory]
    [InlineData(null, "en")]
    [InlineData("c=bn|uic=bn", "bn")]
    [InlineData("c=en|uic=en", "en")]
    [InlineData("c=fr|uic=fr", "en")]
    [InlineData("garbage", "en")]
    public async Task Request_culture_comes_from_the_cookie_and_falls_back_to_english(string? cookie, string expected)
    {
        Assert.Equal(expected, (await CultureFor(cookie)).Name);
    }

    private static DefaultHttpContext Switch(string? culture, string? returnUrl)
    {
        var context = new DefaultHttpContext();
        CultureEndpoint.Switch(context, culture, returnUrl);
        return context;
    }

    [Theory]
    [InlineData("bn", "c%3Dbn%7Cuic%3Dbn")]
    [InlineData("BN", "c%3Dbn%7Cuic%3Dbn")]
    [InlineData("en", "c%3Den%7Cuic%3Den")]
    public void Switch_sets_the_culture_cookie_and_redirects_back(string culture, string cookie)
    {
        var context = Switch(culture, "/groups/1/balances/2?x=1");

        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/groups/1/balances/2?x=1", context.Response.Headers.Location.ToString());
        var setCookie = context.Response.Headers.SetCookie.ToString();
        Assert.StartsWith($"{CookieRequestCultureProvider.DefaultCookieName}={cookie};", setCookie);
        Assert.Contains("path=/", setCookie);
        Assert.Contains("httponly", setCookie);
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("bn-IN")]
    public void Switch_ignores_unsupported_cultures(string? culture)
    {
        var context = Switch(culture, "/groups/1");

        Assert.Equal("/groups/1", context.Response.Headers.Location.ToString());
        Assert.Equal(0, context.Response.Headers.SetCookie.Count);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example/")]
    [InlineData("evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/groups\r\nLocation: https://evil.example/")]
    [InlineData("")]
    [InlineData(null)]
    public void Switch_rejects_return_urls_that_leave_the_site(string? returnUrl)
    {
        var context = Switch("bn", returnUrl);

        Assert.Equal("/", context.Response.Headers.Location.ToString());
        Assert.Equal(1, context.Response.Headers.SetCookie.Count);
    }

    [Theory]
    [InlineData("/", true)]
    [InlineData("/groups/1/new", true)]
    [InlineData("//x", false)]
    [InlineData("/\\x", false)]
    [InlineData("http://x", false)]
    public void Is_local_accepts_only_site_relative_paths(string url, bool expected)
    {
        Assert.Equal(expected, CultureEndpoint.IsLocal(url));
    }
}
