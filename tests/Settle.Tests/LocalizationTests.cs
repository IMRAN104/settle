using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Settle.Domain;
using Settle.Web;
using Settle.Web.Data;
using Settle.Web.Localization;
using Xunit;

namespace Settle.Tests;

internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo culture = CultureInfo.CurrentCulture, uiCulture = CultureInfo.CurrentUICulture;

    public CultureScope(string name) =>
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);

    public void Dispose()
    {
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = uiCulture;
    }

    public static IStringLocalizer<SharedResource> Localizer() =>
        new ServiceCollection()
            .AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance)
            .AddSettleLocalization()
            .BuildServiceProvider()
            .GetRequiredService<IStringLocalizer<SharedResource>>();
}

public sealed partial class LocalizationTests
{
    private static readonly ResourceManager Resources =
        new("Settle.Web.Resources.SharedResource", typeof(SharedResource).Assembly);

    private static Dictionary<string, string> Strings(string culture) =>
        Resources.GetResourceSet(CultureInfo.GetCultureInfo(culture), createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => (string)e.Value!);

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"[\u0980-\u09FF]")]
    private static partial Regex BengaliScript();

    public static TheoryData<string> Translations() =>
        [.. Languages.Supported.Select(c => c.Name).Where(n => n != Languages.Default)];

    [Fact]
    public void Bengali_is_a_supported_translation()
    {
        Assert.Contains("bn", Translations());
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_english_key_has_a_translated_value_and_the_reverse(string culture)
    {
        var english = Strings(CultureInfo.InvariantCulture.Name);
        var translated = Strings(culture);

        Assert.NotEmpty(english);
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), translated.Keys.Order(StringComparer.Ordinal));
        Assert.All(english, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), e.Key));
        Assert.All(translated, e => Assert.False(string.IsNullOrWhiteSpace(e.Value), e.Key));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void Translations_keep_the_same_placeholders(string culture)
    {
        var translated = Strings(culture);
        foreach (var (key, value) in Strings(CultureInfo.InvariantCulture.Name))
            Assert.True(
                Placeholder().Matches(value).Select(m => m.Value).Order().SequenceEqual(
                    Placeholder().Matches(translated[key]).Select(m => m.Value).Order()),
                key);
    }

    [Theory]
    [InlineData("Books.Title")]
    [InlineData("Common.AddExpense")]
    [InlineData("Common.PaidBy")]
    [InlineData("Common.Taka")]
    [InlineData("Group.Balances")]
    [InlineData("Group.SettleUp")]
    [InlineData("Edit.Amount")]
    [InlineData("SplitMode.Equal")]
    [InlineData("Unit.Shares")]
    [InlineData("Error.Title")]
    public void Key_labels_are_written_in_bengali(string key)
    {
        var bengali = Strings("bn")[key];
        Assert.NotEqual(Strings(CultureInfo.InvariantCulture.Name)[key], bengali);
        Assert.Matches(BengaliScript(), bengali);
    }

    [Fact]
    public void Bengali_labels_use_everyday_words_not_formal_ones()
    {
        string[] formal = ["ব্যয়", "পরিশোধ", "সদস্যবৃন্দ"];
        Assert.All(Strings("bn"), e => Assert.DoesNotContain(formal, f => e.Value.Contains(f, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("en", 100300, "1003.00")]
    [InlineData("en", -1, "-0.01")]
    [InlineData("en", 1234567890, "12345678.90")]
    [InlineData("bn", 100300, "১,০০৩.০০")]
    [InlineData("bn", -5000, "-৫০.০০")]
    [InlineData("bn", 1234567890, "১,২৩,৪৫,৬৭৮.৯০")]
    public void Amounts_follow_the_current_language(string culture, long minor, string expected)
    {
        using var scope = new CultureScope(culture);
        Assert.Equal(expected, CultureScope.Localizer().Amount(minor));
    }

    [Theory]
    [InlineData("en", "Tk 66.66")]
    [InlineData("bn", "৬৬.৬৬ টাকা")]
    public void Taka_amounts_put_the_currency_where_readers_expect_it(string culture, string expected)
    {
        using var scope = new CultureScope(culture);
        Assert.Equal(expected, CultureScope.Localizer().Taka(6666));
    }

    [Theory]
    [InlineData("en", "2026-01-05 13:07", "Revision 12")]
    [InlineData("bn", "৫ জানুয়ারী ২০২৬, সন্ধ্যা ৭:০৭", "রিভিশন ১২")]
    public void Dates_and_counts_follow_the_current_language(string culture, string date, string revision)
    {
        using var scope = new CultureScope(culture);
        var l = CultureScope.Localizer();
        Assert.Equal(date, l.Date(new DateTimeOffset(2026, 1, 5, 19, 7, 0, TimeSpan.FromHours(6))));
        Assert.Equal(revision, l.Revision(12));
    }

    // Recorded times are stored in UTC; Bengali shows them in Dhaka (UTC+6) on a 12-hour clock.
    [Theory]
    [InlineData(17, 0, "৫ জানুয়ারী ২০২৬, রাত ১১:০০")]
    [InlineData(18, 30, "৬ জানুয়ারী ২০২৬, রাত ১২:৩০")]
    [InlineData(22, 15, "৬ জানুয়ারী ২০২৬, ভোর ৪:১৫")]
    [InlineData(2, 5, "৫ জানুয়ারী ২০২৬, সকাল ৮:০৫")]
    [InlineData(6, 0, "৫ জানুয়ারী ২০২৬, দুপুর ১২:০০")]
    [InlineData(10, 45, "৫ জানুয়ারী ২০২৬, বিকাল ৪:৪৫")]
    [InlineData(12, 0, "৫ জানুয়ারী ২০২৬, সন্ধ্যা ৬:০০")]
    [InlineData(14, 0, "৫ জানুয়ারী ২০২৬, রাত ৮:০০")]
    public void Bengali_times_are_dhaka_time_with_the_part_of_the_day(int utcHour, int minute, string expected)
    {
        using var scope = new CultureScope("bn");
        Assert.Equal(expected, CultureScope.Localizer().Date(new DateTimeOffset(2026, 1, 5, utcHour, minute, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void English_times_stay_utc_on_a_24_hour_clock()
    {
        using var scope = new CultureScope("en");
        Assert.Equal("2026-01-05 17:00", CultureScope.Localizer().Date(new DateTimeOffset(2026, 1, 5, 23, 0, 0, TimeSpan.FromHours(6))));
    }

    [Theory]
    [InlineData("১২", "12")]
    [InlineData(" ১২৩.৫০ ", " 123.50 ")]
    [InlineData("1২.0৫", "12.05")]
    [InlineData("abc", "abc")]
    [InlineData("", "")]
    public void Digits_to_ascii_turns_bengali_digits_into_ascii(string text, string expected)
    {
        Assert.Equal(expected, Digits.ToAscii(text));
    }

    [Fact]
    public void Bengali_digit_amounts_and_shares_parse_like_ascii()
    {
        Assert.Equal(1200, Money.Parse(Digits.ToAscii("১২")));
        Assert.Equal(100350, Money.Parse(Digits.ToAscii("১০০৩.৫০")));
        Assert.Throws<ArgumentException>(() => Money.Parse(Digits.ToAscii("১.২৩৪")));
        Assert.Equal(3, PortionInput.ParseWeight(SplitMode.Shares, "৩"));
        Assert.Equal(1250, PortionInput.ParseWeight(SplitMode.Exact, "১২.৫০"));
        Assert.Equal(5000, PortionInput.ParseWeight(SplitMode.Percent, "৫০"));
        Assert.Throws<ArgumentException>(() => PortionInput.ParseWeight(SplitMode.Shares, "০"));
    }

    [Fact]
    public void Ascii_digits_are_unchanged_for_native_digit_conversion_in_english()
    {
        Assert.Equal("12.50", Digits.ToNative("12.50", CultureInfo.GetCultureInfo("en")));
        Assert.Equal("১২.৫০", Digits.ToNative("12.50", CultureInfo.GetCultureInfo("bn")));
    }

    [Fact]
    public async Task Messages_users_can_see_have_bengali_translations()
    {
        using var db = new TempDatabase("settle-i18n");
        var store = db.CreateStore();
        await store.Initialize();
        var messages = new List<string>
        {
            Assert.Throws<ArgumentException>(() => Money.Parse("")).Message,
            Assert.Throws<ArgumentException>(() => Money.Parse("99999999999999999.99")).Message,
            Assert.Throws<ArgumentException>(() => PortionInput.ParseWeight(SplitMode.Shares, "x")).Message,
            Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Equal, [])).Message,
            Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Shares, [new(1, 0)])).Message,
            Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Exact, [new(1, 99)])).Message,
            Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Percent, [new(1, 99)])).Message,
            Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, (SplitMode)99, [new(1, 1)])).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.Create(" ", "A, B"))).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.Create(new string('x', BookStore.MaxGroupNameLength + 1), "A, B"))).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.Create("Mess", string.Join(',', Enumerable.Range(0, BookStore.MaxMembers + 1))))).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.Create("Mess", "A, " + new string('x', BookStore.MaxMemberNameLength + 1)))).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(1, " "))).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(1, new string('x', Ledger.MaxLabelLength + 1)))).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(1, CategoryCatalog.Code("gas")))).Message,
            (await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(999, "Tea"))).Message,
        };

        using var scope = new CultureScope("bn");
        var l = CultureScope.Localizer();
        Assert.All(messages, m =>
        {
            Assert.NotEqual(m, l.Message(m));
            Assert.Matches(BengaliScript(), l.Message(m));
        });
    }

    [Fact]
    public void Unknown_messages_fall_back_to_the_original_text()
    {
        using var scope = new CultureScope("bn");
        Assert.Equal("Something nobody translated.", CultureScope.Localizer().Message("Something nobody translated."));
    }

    [Fact]
    public void Unsupported_ui_culture_falls_back_to_english_resources()
    {
        using var scope = new CultureScope("fr");
        Assert.Equal("Group books", CultureScope.Localizer()["Books.Title"]);
    }
}
