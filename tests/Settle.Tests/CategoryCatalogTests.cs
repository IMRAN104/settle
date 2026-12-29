using System.Text;
using Settle.Web.Data;
using Settle.Web.Localization;
using Xunit;

namespace Settle.Tests;

public sealed class CategoryCatalogTests
{
    private static readonly string[] BriefOrder =
        ["bazar", "rice", "gas", "electricity", "water", "internet", "rent", "maid", "transport", "repairs", "misc"];

    private static IReadOnlyList<CategoryOption> Options(string culture, string[]? custom = null, string? current = null)
    {
        using var scope = new CultureScope(culture);
        return CategoryOptions.Build(CultureScope.Localizer(), custom ?? [], current);
    }

    private static string[] Found(IReadOnlyList<CategoryOption> options, string query) =>
        [.. CategoryOptions.Filter(options, query).Select(o => o.Value)];

    [Fact]
    public void Built_ins_follow_the_brief_order_and_store_stable_codes()
    {
        Assert.Equal(BriefOrder, CategoryCatalog.BuiltInKeys);
        Assert.Equal(BriefOrder.Select(k => "category:" + k), Options("en").Select(o => o.Value));
        Assert.All(Options("en"), o => Assert.Equal(CategoryKind.BuiltIn, o.Kind));
    }

    [Theory]
    [InlineData("en", "Bazar (groceries)", "Gas", "Electricity bill", "Maid (bua)")]
    [InlineData("bn", "বাজার", "গ্যাস", "বিদ্যুৎ বিল", "বুয়া")]
    public void Built_in_names_follow_the_page_language(string culture, string bazar, string gas, string electricity, string maid)
    {
        using var scope = new CultureScope(culture);
        var l = CultureScope.Localizer();
        Assert.Equal(bazar, l.Category("category:bazar"));
        Assert.Equal(gas, l.Category("category:gas"));
        Assert.Equal(electricity, l.Category("category:electricity"));
        Assert.Equal(maid, l.Category("category:maid"));
        Assert.Equal(gas, Options(culture)[2].Name);
    }

    [Fact]
    public void Custom_names_follow_the_built_ins_then_an_old_label_as_typed()
    {
        var options = Options("en", ["Dish bill", "Murgi", "dish BILL"], "Friday bazar");

        Assert.Equal(["Dish bill", "Murgi", "Friday bazar"], options.Skip(BriefOrder.Length).Select(o => o.Value));
        Assert.Equal([CategoryKind.Custom, CategoryKind.Custom, CategoryKind.Legacy], options.Skip(BriefOrder.Length).Select(o => o.Kind));
        Assert.Equal(BriefOrder.Length + 1, Options("en", ["Murgi"], "Murgi").Count);
        Assert.Equal(BriefOrder.Length, Options("en", [], "category:gas").Count);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("bn")]
    public void Search_finds_built_ins_by_their_english_or_bengali_name_in_either_language(string culture)
    {
        var options = Options(culture);
        Assert.Equal(["category:gas"], Found(options, "gas"));
        Assert.Equal(["category:gas"], Found(options, "গ্যাস"));
        Assert.Equal(["category:electricity"], Found(options, "বিদ্যুৎ"));
        Assert.Equal(["category:electricity"], Found(options, "  ELECTRIC "));
        Assert.Equal(["category:rent"], Found(options, "ভাড়া"));
        Assert.Equal(["category:maid"], Found(options, "bua"));
    }

    [Fact]
    public void Search_compares_composed_text_and_keeps_bangla_vowel_signs()
    {
        var options = Options("bn", ["ছাদ ভাড়া"]);
        Assert.Equal(["category:rent", "ছাদ ভাড়া"], Found(options, "ভাড়া".Normalize(NormalizationForm.FormD)));
        Assert.Equal(["category:electricity"], Found(options, "বিদ্যু"));
        Assert.Empty(Found(options, "বদ"));
    }

    [Fact]
    public void Search_ignores_invisible_joiners_some_bangla_keyboards_type()
    {
        var options = Options("bn", ["র\u200D্যাক ভাড়া"]);
        Assert.Equal(["category:gas"], Found(options, "গ্\u200Cযা"));
        Assert.Equal(["category:electricity"], Found(options, "বিদ্\u200Dযু"));
        Assert.Equal(["র\u200D্যাক ভাড়া"], Found(options, "র্যাক"));
        Assert.Equal("category:gas", CategoryOptions.Resolve(options, "গ্\u200Dযাস"));
        Assert.Equal(("", "গ্যা", "স"), CategoryOptions.Highlight("গ্যাস", "গ\u200C্যা"));
        // The stored name keeps what was typed.
        Assert.Equal("র\u200D্যাক", CategoryCatalog.Normalize("র\u200D্যাক"));
    }

    // Older Bangla text spells khanda ta as ta + virama + ZWJ instead of U+09CE.
    [Theory]
    [InlineData("en")]
    [InlineData("bn")]
    public void The_older_khanda_ta_spelling_finds_the_built_in_electricity_bill(string culture)
    {
        const string older = "\u09AC\u09BF\u09A6\u09CD\u09AF\u09C1\u09A4\u09CD\u200D \u09AC\u09BF\u09B2";
        const string current = "\u09AC\u09BF\u09A6\u09CD\u09AF\u09C1\u09CE \u09AC\u09BF\u09B2";
        var options = Options(culture);

        Assert.Equal(["category:electricity"], Found(options, older));
        Assert.Equal(["category:electricity"], Found(options, current));
        Assert.Equal("category:electricity", CategoryOptions.Resolve(options, older));
        Assert.Equal("category:electricity", CategoryOptions.Resolve(options, current));
        Assert.Equal(current, CategoryCatalog.SearchKey(older));
        // Only the search key changes; a stored name keeps the spelling it was typed in.
        Assert.Equal(older, CategoryCatalog.Normalize(older));
        var custom = Options(culture, [older + " (meter 2)"]);
        Assert.Equal(older + " (meter 2)", Assert.Single(Found(custom, current + " (meter")));
    }

    [Theory]
    [InlineData("\u200D")]
    [InlineData("\u200C\u200D")]
    [InlineData(" \u200D \u200C ")]
    [InlineData("")]
    public void Text_with_nothing_visible_resolves_to_no_category(string typed)
    {
        // An invisible name saved before the store rejected them must not swallow empty input.
        var options = Options("en", ["\u200D", "Murgi"]);
        Assert.Equal("", CategoryCatalog.SearchKey(typed));
        Assert.Null(CategoryOptions.Resolve(options, typed));
    }

    [Fact]
    public void Search_includes_custom_and_old_labels_and_can_find_nothing()
    {
        var options = Options("en", ["Murgi"], "Friday bazar");
        Assert.Equal(["Murgi"], Found(options, "murg"));
        Assert.Equal(["category:bazar", "Friday bazar"], Found(options, "bazar"));
        Assert.Empty(Found(options, "zzz"));
        Assert.Equal(options.Count, Found(options, "  ").Length);
    }

    // The add row must not read like the built-in Miscellaneous (অন্যান্য) right above it.
    [Theory]
    [InlineData("en", "+ Add a new category", "Miscellaneous")]
    [InlineData("bn", "+ নতুন ধরন যোগ করুন", "অন্যান্য")]
    public void The_add_row_says_it_adds_a_category_unlike_miscellaneous(string culture, string add, string misc)
    {
        using var scope = new CultureScope(culture);
        var l = CultureScope.Localizer();
        Assert.Equal(add, l["Picker.Other"].Value);
        Assert.Equal(misc, l[CategoryCatalog.ResourceKey("misc")].Value);
        Assert.DoesNotContain("অন্য", add);
        Assert.DoesNotContain("Other", add);
    }

    [Fact]
    public void Highlight_marks_the_matching_part_of_the_visible_name()
    {
        Assert.Equal(("Electricity ", "bil", "l"), CategoryOptions.Highlight("Electricity bill", " BIL"));
        Assert.Equal(("", "বিদ্যুৎ", " বিল"), CategoryOptions.Highlight("বিদ্যুৎ বিল", "বিদ্যুৎ"));
        Assert.Null(CategoryOptions.Highlight("Gas", "গ্যাস"));
        Assert.Null(CategoryOptions.Highlight("Gas", ""));
    }

    [Theory]
    [InlineData("gas", "category:gas")]
    [InlineData(" GAS ", "category:gas")]
    [InlineData("গ্যাস", "category:gas")]
    [InlineData("বাসা ভাড়া", "category:rent")]
    [InlineData("house RENT", "category:rent")]
    [InlineData("murgi", "Murgi")]
    [InlineData("Tea", null)]
    [InlineData("Friday bazar", null)]
    [InlineData("   ", null)]
    public void Resolve_reuses_a_built_in_or_saved_name(string typed, string? expected)
    {
        Assert.Equal(expected, CategoryOptions.Resolve(Options("en", ["Murgi"], "Friday bazar"), typed));
    }
}
