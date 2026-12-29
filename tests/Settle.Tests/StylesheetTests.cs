using System.Text.RegularExpressions;
using Xunit;

namespace Settle.Tests;

// Reads wwwroot/book.css as text and checks the declarations a rule ends up with.
public sealed partial class StylesheetTests
{
    private static readonly string Css = Comment().Replace(RepoFiles.Read("src", "Settle.Web", "wwwroot", "book.css"), "");

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    // Innermost blocks only, so rules inside @media are found by their own selectors.
    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")]
    private static partial Regex Rule();

    // Every declaration of every rule whose selector list names the selector exactly, in source order.
    private static List<(string Property, string Value)> Declarations(string selector) =>
    [
        .. Rule().Matches(Css)
            .Where(m => m.Groups[1].Value.Split(',').Any(s => Regex.Replace(s.Trim(), @"\s+", " ") == selector))
            .SelectMany(m => m.Groups[2].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(d => d.Split(':', 2))
            .Where(p => p.Length == 2)
            .Select(p => (p[0].Trim(), p[1].Trim()))
    ];

    private static string? Last(string selector, string property) =>
        Declarations(selector).LastOrDefault(d => d.Property == property).Value;

    [Fact]
    public void Owed_balances_are_neutral_not_error_red()
    {
        Assert.Equal("var(--text-primary)", Last(".debt", "color"));
        Assert.DoesNotContain(Declarations(".debt"), d => d.Value.Contains("--danger", StringComparison.Ordinal));
        Assert.Equal("var(--success)", Last(".credit", "color"));
    }

    [Theory]
    [InlineData(".primary-nav ul")]
    [InlineData(".footer-links ul")]
    public void Header_and_footer_link_lists_show_no_bullets_or_indent(string selector)
    {
        Assert.Equal("none", Last(selector, "list-style"));
        Assert.Equal("0", Last(selector, "padding"));
    }
}
