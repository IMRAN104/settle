using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Settle.Web;
using Settle.Web.Components;
using Settle.Web.Components.Brand;
using Settle.Web.Localization;
using Xunit;

namespace Settle.Tests;

public sealed partial class BrandTests
{
    private const string MonogramPath = "M4 5H9V7H7.5V17H9V19H4V17H5.5V7H4Z M11 5H20V7H13V11H19V13H13V17H20V19H11Z";

    private static readonly string[] ProjectUrls =
    [
        "https://shadowdiff.demos.imranemon.xyz/",
        "https://seathold.demos.imranemon.xyz/",
        "https://deedlog.demos.imranemon.xyz/",
        "/",
    ];

    private sealed record Link(string Href, string Attributes, string Text);

    [GeneratedRegex(@"<a\b([^>]*)>(.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"href=""([^""]*)""")]
    private static partial Regex Href();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"<button\b([^>]*)>(.*?)</button>", RegexOptions.Singleline)]
    private static partial Regex Button();

    private static async Task<string> Render<TComponent>(string culture, string uri = "http://localhost/", Dictionary<string, object?>? parameters = null)
        where TComponent : IComponent
    {
        using var scope = new CultureScope(culture);
        await using var services = new ServiceCollection()
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSingleton<NavigationManager>(new TestNavigationManager(uri))
            .AddSettleLocalization()
            .BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        return await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var view = parameters is null ? ParameterView.Empty : ParameterView.FromDictionary(parameters);
            return (await renderer.RenderComponentAsync<TComponent>(view)).ToHtmlString();
        });
    }

    private static List<Link> Links(string html, string? within = null)
    {
        if (within is not null)
        {
            var start = html.IndexOf(within, StringComparison.Ordinal);
            Assert.True(start >= 0, within);
            html = html[start..html.IndexOf("</nav>", start, StringComparison.Ordinal)];
        }
        return [.. Anchor().Matches(html).Select(m => new Link(
            System.Net.WebUtility.HtmlDecode(Href().Match(m.Groups[1].Value).Groups[1].Value),
            m.Groups[1].Value,
            System.Net.WebUtility.HtmlDecode(Tag().Replace(m.Groups[2].Value, "")).Trim()))];
    }

    private static string Decode(string html) => System.Net.WebUtility.HtmlDecode(html);

    [Fact]
    public async Task Header_shows_the_monogram_wordmark_and_product_lockup()
    {
        var html = await Render<SiteHeader>("en");

        Assert.Contains(MonogramPath, html);
        Assert.Contains("fill=\"var(--logo-bg, #0F5C5A)\"", html);
        Assert.Contains("width=\"28\"", html);
        var links = Links(html);
        var brand = Assert.Single(links, l => l.Href == "https://demos.imranemon.xyz/");
        Assert.Equal("Imran Emon", brand.Text);
        Assert.Contains("aria-label=\"Imran Emon portfolio\"", brand.Attributes);
        Assert.Contains(links, l => l.Href == "/" && l.Text == "Settle" && l.Attributes.Contains("product-name", StringComparison.Ordinal));
        // A bare "#main" resolves against <base href="/"> to "/#main"; site.js must take the click
        // and focus main in place, so the link has to carry its hook.
        Assert.Equal("#main", links[0].Href);
        Assert.Contains("data-skip-link", links[0].Attributes);
        Assert.Equal("Skip to content", links[0].Text);
    }

    [Fact]
    public async Task Header_project_nav_links_every_project_and_marks_only_settle_current()
    {
        var html = await Render<SiteHeader>("en");

        var projects = Links(html, "<nav class=\"primary-nav\"");
        Assert.Equal(ProjectUrls, projects.Select(p => p.Href));
        Assert.Equal(["ShadowDiff", "SeatHold", "DeedLog", "Settle"], projects.Select(p => p.Text));
        var current = Assert.Single(projects, p => p.Attributes.Contains("aria-current", StringComparison.Ordinal));
        Assert.Equal("Settle", current.Text);
        Assert.Contains("aria-current=\"page\"", current.Attributes);
        Assert.Single(Regex.Matches(html, "aria-current=\"page\""));
    }

    [Theory]
    [InlineData("en", "Projects", "Dark theme", "Switch between light and dark theme", "Projects menu", "Skip to content")]
    [InlineData("bn", "প্রজেক্ট", "ডার্ক থিম", "লাইট আর ডার্ক থিম বদলান", "প্রজেক্টের মেনু", "মূল অংশে যান")]
    public async Task Header_labels_follow_the_current_language(string culture, string nav, string theme, string themeTitle, string menu, string skip)
    {
        var html = Decode(await Render<SiteHeader>(culture));

        Assert.Contains($"aria-label=\"{nav}\"", html);
        Assert.Contains($">{skip}</a>", html);
        var buttons = Button().Matches(html).Select(m => m.Groups[1].Value).ToList();
        var toggle = Assert.Single(buttons, b => b.Contains("data-theme-toggle", StringComparison.Ordinal));
        Assert.Contains($"aria-label=\"{theme}\"", toggle);
        Assert.Contains($"title=\"{themeTitle}\"", toggle);
        Assert.Contains("aria-pressed=\"false\"", toggle);
        Assert.Contains("type=\"button\"", toggle);
        var menuButton = Assert.Single(buttons, b => b.Contains("data-menu-toggle", StringComparison.Ordinal));
        Assert.Contains($"aria-label=\"{menu}\"", menuButton);
        Assert.Contains("aria-controls=\"primary-nav\"", menuButton);
        Assert.Contains("aria-expanded=\"false\"", menuButton);
        Assert.Contains("id=\"primary-nav\"", html);
        Assert.Contains("Imran Emon", html);
        Assert.Contains(">Settle</a>", html);
    }

    [Fact]
    public async Task Header_holds_the_language_switcher_before_the_theme_toggle()
    {
        var html = await Render<SiteHeader>("en");

        var languages = html.IndexOf("class=\"languages\"", StringComparison.Ordinal);
        var theme = html.IndexOf("data-theme-toggle", StringComparison.Ordinal);
        var menu = html.IndexOf("data-menu-toggle", StringComparison.Ordinal);
        Assert.True(languages >= 0 && languages < theme && theme < menu);
    }

    [Theory]
    [InlineData("en", "en", "bn")]
    [InlineData("bn", "bn", "en")]
    public async Task Language_switcher_marks_the_current_language(string culture, string current, string other)
    {
        var html = Decode(await Render<LanguageSwitcher>(culture, "http://localhost/groups/1/balances/2"));

        var buttons = Button().Matches(html).ToDictionary(
            m => Regex.Match(m.Groups[1].Value, "value=\"([^\"]+)\"").Groups[1].Value,
            m => (Attributes: m.Groups[1].Value, Text: Tag().Replace(m.Groups[2].Value, " ").Trim()));
        Assert.Contains("aria-current=\"true\"", buttons[current].Attributes);
        Assert.DoesNotContain("aria-current", buttons[other].Attributes);
        Assert.All(buttons, b => Assert.DoesNotContain("disabled", b.Value.Attributes));
        Assert.Contains("lang=\"en\"", buttons["en"].Attributes);
        Assert.Contains("lang=\"bn\"", buttons["bn"].Attributes);
        Assert.StartsWith("EN", buttons["en"].Text);
        Assert.Contains("English", buttons["en"].Text);
        Assert.Equal("বাংলা", buttons["bn"].Text);
        Assert.Contains($"action=\"{CultureEndpoint.Path}\"", html);
        Assert.Contains("method=\"get\"", html);
        Assert.Contains("name=\"returnUrl\" value=\"/groups/1/balances/2\"", html);
    }

    [Fact]
    public async Task Footer_links_portfolio_projects_github_and_source()
    {
        var html = await Render<SiteFooter>("en");

        Assert.Contains(MonogramPath, html);
        Assert.Contains("width=\"24\"", html);
        var links = Links(html, "<nav class=\"footer-links\"");
        Assert.Equal(
            ["https://demos.imranemon.xyz/", .. ProjectUrls, "https://github.com/IMRAN104", "https://github.com/IMRAN104/Settle"],
            links.Select(l => l.Href));
        Assert.Equal(["Portfolio", "ShadowDiff", "SeatHold", "DeedLog", "Settle", "GitHub", "Settle source code"], links.Select(l => l.Text));
        var brand = Links(html)[0];
        Assert.Equal(Portfolio.Url, brand.Href);
        Assert.Contains("Imran Emon", brand.Text);
        Assert.Contains("Senior .NET Engineer", brand.Text);
        Assert.Contains($"© {DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture)} Imran Emon", Decode(html));
        Assert.Contains("aria-label=\"Portfolio and projects\"", html);
    }

    [Fact]
    public async Task Footer_is_localized_in_bengali_with_bengali_digits_for_the_year()
    {
        var html = Decode(await Render<SiteFooter>("bn"));

        var year = Digits.ToNative(DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture), CultureInfo.GetCultureInfo("bn"));
        Assert.Contains($"© {year} Imran Emon", html);
        Assert.Contains("সিনিয়র .NET ইঞ্জিনিয়ার", html);
        Assert.Contains("aria-label=\"পোর্টফোলিও আর প্রজেক্ট\"", html);
        Assert.Contains(">পোর্টফোলিও</a>", html);
        Assert.Contains(">DeedLog</a>", html);
    }

    [Fact]
    public async Task Head_loads_the_theme_script_before_the_stylesheet()
    {
        var html = await Render<SiteHead>("en");

        var script = Regex.Match(html, "<script[^>]*src=\"site.js\"[^>]*>");
        Assert.True(script.Success, html);
        Assert.DoesNotContain("defer", script.Value);
        Assert.DoesNotContain("async", script.Value);
        Assert.DoesNotContain("module", script.Value);
        var stylesheet = html.IndexOf("href=\"book.css\"", StringComparison.Ordinal);
        Assert.True(stylesheet > script.Index, html);
        Assert.True(html.IndexOf("<base href=\"/\"", StringComparison.Ordinal) < script.Index);
    }
}
