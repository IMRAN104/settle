using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Settle.Domain;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public sealed class CategoryStoreTests : IDisposable
{
    private readonly TempDatabase db = new("settle-categories");
    private readonly BookStore store;

    public CategoryStoreTests() => store = db.CreateStore();

    public void Dispose() => db.Dispose();

    [Fact]
    public async Task Custom_categories_are_saved_per_group_in_the_order_added()
    {
        var other = await db.SeedTwoGroupsAsync();

        Assert.Equal("Murgi", await store.AddCategory(1, "  Murgi "));
        Assert.Equal("Dish bill", await store.AddCategory(1, "Dish bill"));

        Assert.Equal(["Murgi", "Dish bill"], await store.Categories(1));
        Assert.Empty(await store.Categories(other));
    }

    [Fact]
    public async Task Adding_a_name_the_group_already_has_reuses_it()
    {
        await store.Initialize();
        await store.AddCategory(1, "Dish bill");
        var decomposed = "ছাদ".Normalize(NormalizationForm.FormD) + " ভাড়া";
        var composed = await store.AddCategory(1, decomposed);

        Assert.Equal("Dish bill", await store.AddCategory(1, "DISH BILL"));
        Assert.Equal(composed, await store.AddCategory(1, composed.Normalize(NormalizationForm.FormD)));
        Assert.Equal(["Dish bill", composed], await store.Categories(1));
        Assert.True(composed.IsNormalized(NormalizationForm.FormC));
    }

    [Theory]
    [InlineData("   ", "Give the new category a name.")]
    [InlineData("\u200D", "Give the new category a name.")]
    [InlineData("\u200C\u200D", "Give the new category a name.")]
    [InlineData(" \u200D \u200C ", "Give the new category a name.")]
    [InlineData("category:gas", "A category name cannot start with \"category:\".")]
    [InlineData("CATEGORY:rent", "A category name cannot start with \"category:\".")]
    public async Task Unusable_names_are_rejected(string name, string message)
    {
        await store.Initialize();
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(1, name));
        Assert.Equal(message, ex.Message);
        Assert.Empty(await store.Categories(1));
    }

    [Fact]
    public async Task Joiners_inside_a_real_name_are_kept()
    {
        await store.Initialize();
        const string rack = "\u09B0\u200D\u09CD\u09AF\u09BE\u0995 \u09AD\u09BE\u09A1\u09BC\u09BE";
        Assert.Equal(rack, await store.AddCategory(1, rack));
        Assert.Equal([rack], await store.Categories(1));
    }

    [Fact]
    public async Task An_invisible_name_is_rejected_in_bengali_too()
    {
        await store.Initialize();
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(1, "\u200D"));
        using var scope = new CultureScope("bn");
        Assert.Equal("নতুন খরচের ধরনের একটা নাম দিন।", CultureScope.Localizer()[ex.Message].Value);
    }

    [Fact]
    public async Task Names_follow_the_expense_label_length_limit()
    {
        await store.Initialize();
        var longest = new string('a', Ledger.MaxLabelLength);
        Assert.Equal(longest, await store.AddCategory(1, $" {longest} "));
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(1, longest + "b"));
        Assert.Equal("Keep the category name within 200 characters.", ex.Message);
    }

    [Fact]
    public async Task A_group_keeps_at_most_fifty_custom_names_but_can_still_reuse_them()
    {
        var other = await db.SeedTwoGroupsAsync();
        for (var i = 1; i <= BookStore.MaxCustomCategories; i++)
            await store.AddCategory(1, $"Name {i}");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(1, "One too many"));
        Assert.Equal("A group can keep up to 50 categories of its own.", ex.Message);
        Assert.Equal(BookStore.TooManyCategories, ex.Message);
        Assert.Equal(50, (await store.Categories(1)).Count);

        Assert.Equal("Name 7", await store.AddCategory(1, "name 7"));
        Assert.Equal("Tea", await store.AddCategory(other, "Tea"));
    }

    [Theory]
    [InlineData("en", "A group can keep up to 50 categories of its own.")]
    [InlineData("bn", "একটি খাতায় নিজের খরচের ধরন ৫০টির বেশি রাখা যাবে না।")]
    public void The_category_cap_message_is_localized(string culture, string expected)
    {
        using var scope = new CultureScope(culture);
        Assert.Equal(expected, Settle.Web.Localization.Localized.Message(CultureScope.Localizer(), BookStore.TooManyCategories));
    }

    [Fact]
    public async Task Adding_to_a_missing_group_says_the_group_is_gone()
    {
        await store.Initialize();
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => store.AddCategory(999, "Tea"));
        Assert.Equal("This group no longer exists.", ex.Message);
    }

    [Fact]
    public async Task Initialize_adds_the_categories_table_to_an_older_book_without_losing_bills()
    {
        await store.Initialize();
        var fresh = await Schema();
        await Execute("""DROP TABLE "Categories";""");
        Assert.Empty(await Schema());

        await store.Initialize();

        Assert.Equal(fresh, await Schema());
        var book = await store.Read(1);
        Assert.Equal(3, book!.Ledger.Expenses.Count());
        Assert.Single(await store.List());
        Assert.Equal("Tea", await store.AddCategory(1, "Tea"));
        Assert.Equal(["Tea"], await store.Categories(1));
    }

    [Fact]
    public async Task Initialize_keeps_saved_categories()
    {
        await store.Initialize();
        await store.AddCategory(1, "Tea");
        await store.Initialize();
        Assert.Equal(["Tea"], await store.Categories(1));
    }

    private async Task Execute(string sql)
    {
        await using var context = await db.Factory.CreateDbContextAsync();
        await context.Database.ExecuteSqlRawAsync(sql);
    }

    // The stored CREATE statements for the categories table and its index.
    private async Task<List<string>> Schema()
    {
        await using var connection = new SqliteConnection($"Data Source={db.Path}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE tbl_name = 'Categories' ORDER BY name";
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            result.Add(reader.GetString(0));
        return result;
    }
}
