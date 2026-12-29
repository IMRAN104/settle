using Settle.Web.Components;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

// The category picker on the expense form, driven through the page like a user would.
public sealed class CategoryPickerTests : IDisposable
{
    private readonly TempDatabase db = new("settle-picker");

    public void Dispose() => db.Dispose();

    [Fact]
    public async Task A_built_in_found_in_bengali_is_stored_by_key_and_shown_in_english_later()
    {
        await db.CreateStore().Initialize();
        using (new CultureScope("bn"))
        {
            var nav = new TestNavigationManager("http://localhost/groups/1/new");
            await using var host = db.CreateHost(nav);
            var rootId = await host.MountAsync<Routes>();
            await host.WaitForTextAsync(rootId, "খরচের ধরন");
            await host.ChooseCategoryAsync(rootId, "গ্যাস", "যোগ করুন");
            await host.SetInputAsync(rootId, "কত টাকা", "৪০০");
            await host.SubmitFormAsync(rootId);
            Assert.Equal("http://localhost/groups/1", nav.Uri);
            await host.WaitForTextAsync(rootId, "গ্যাস");
            Assert.Empty(host.UnhandledExceptions);
        }

        var book = await db.CreateStore().Read(1);
        var gas = Assert.Single(book!.Ledger.Expenses, e => e.Expense.Total == 40000);
        Assert.Equal(CategoryCatalog.Code("gas"), gas.Expense.Label);
        Assert.Empty(await db.CreateStore().Categories(1));

        using (new CultureScope("en"))
        {
            var nav = new TestNavigationManager("http://localhost/groups/1");
            await using var host = db.CreateHost(nav);
            var rootId = await host.MountAsync<Routes>();
            var text = await host.WaitForTextAsync(rootId, "Mirpur Mess");
            Assert.Contains("Gas", text);
            Assert.DoesNotContain("category:gas", text);
        }
    }

    [Fact]
    public async Task A_custom_name_is_saved_for_the_group_and_offered_again()
    {
        await db.CreateStore().Initialize();
        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.ChooseCategoryAsync(rootId, "Murgi");
        await host.SetInputAsync(rootId, "Amount in taka", "300");
        await host.SubmitFormAsync(rootId);
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Equal(["Murgi"], await db.CreateStore().Categories(1));

        await host.NavigateAsync(nav, "http://localhost/groups/1/new");
        await host.WaitForTextAsync(rootId, "Record expense");
        await host.OpenCategoriesAsync(rootId);
        Assert.Contains("Murgi", await host.WaitForTextAsync(rootId, "+ Add a new category"));

        // Typing the saved name again picks the existing row instead of adding a copy.
        await host.ChooseCategoryAsync(rootId, "murgi");
        await host.SetInputAsync(rootId, "Amount in taka", "200");
        await host.SubmitFormAsync(rootId);
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Equal(["Murgi"], await db.CreateStore().Categories(1));

        var book = await db.CreateStore().Read(1);
        Assert.Equal(2, book!.Ledger.Expenses.Count(e => e.Expense.Label == "Murgi"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task The_form_still_renders_and_saves_when_picker_js_fails_to_load()
    {
        await db.CreateStore().Initialize();
        var js = new FailingImportJsRuntime();
        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav, js);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.OpenCategoriesAsync(rootId);
        await host.ChooseCategoryAsync(rootId, "Gas");
        await host.SetInputAsync(rootId, "Amount in taka", "450");
        await host.SubmitFormAsync(rootId);

        Assert.True(js.Imports > 0);
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        var book = await db.CreateStore().Read(1);
        Assert.Single(book!.Ledger.Expenses, e => e.Expense.Total == 45000 && e.Expense.Label == CategoryCatalog.Code("gas"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_typed_built_in_is_taken_when_leaving_the_field_without_picking(bool byTab)
    {
        await db.CreateStore().Initialize();
        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.TypeCategoryAsync(rootId, " gas ");
        await host.LeaveCategoryAsync(rootId, byTab);
        Assert.Equal("Gas", (await host.GetAttributesAsync(rootId, "category"))!["value"]);
        await host.SetInputAsync(rootId, "Amount in taka", "450");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        var book = await db.CreateStore().Read(1);
        Assert.Single(book!.Ledger.Expenses, e => e.Expense.Total == 45000 && e.Expense.Label == CategoryCatalog.Code("gas"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Editing_by_typing_a_new_category_and_leaving_saves_that_category()
    {
        await db.CreateStore().Initialize();
        var bazarId = Mirpur.OpeningEvents().First().Expense.Id;
        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazarId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Save correction");

        await host.TypeCategoryAsync(rootId, "বিদ্যুৎ বিল");
        await host.LeaveCategoryAsync(rootId, byTab: false);
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        var book = await db.CreateStore().Read(1);
        Assert.Equal(CategoryCatalog.Code("electricity"), book!.Ledger.Expenses.Single(e => e.Expense.Id == bazarId).Expense.Label);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Typed_text_that_names_no_category_stays_with_an_error_and_blocks_saving()
    {
        await db.CreateStore().Initialize();
        var bazarId = Mirpur.OpeningEvents().First().Expense.Id;
        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazarId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Save correction");

        await host.TypeCategoryAsync(rootId, "gazz");
        await host.LeaveCategoryAsync(rootId, byTab: true);
        var field = (await host.GetAttributesAsync(rootId, "category"))!;
        Assert.Equal("gazz", field["value"]);
        Assert.Equal("true", field["aria-invalid"]);
        Assert.Equal("category-error", field["aria-describedby"]);
        Assert.Contains("Pick a category from the list, or add a new one.", await host.GetTextAsync(rootId));

        await host.SubmitFormAsync(rootId);
        Assert.Equal($"http://localhost/groups/1/edit/{bazarId}", nav.Uri);
        var book = await db.CreateStore().Read(1);
        Assert.Equal(1, book!.Ledger.Expenses.Single(e => e.Expense.Id == bazarId).Revision);

        // Fixing the text clears the error and the form saves the category it now names.
        await host.TypeCategoryAsync(rootId, "Gas");
        await host.LeaveCategoryAsync(rootId, byTab: true);
        Assert.False((await host.GetAttributesAsync(rootId, "category"))!.ContainsKey("aria-invalid"));
        Assert.DoesNotContain("Pick a category from the list", await host.GetTextAsync(rootId));
        await host.SubmitFormAsync(rootId);
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        book = await db.CreateStore().Read(1);
        Assert.Equal(CategoryCatalog.Code("gas"), book!.Ledger.Expenses.Single(e => e.Expense.Id == bazarId).Expense.Label);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Bengali_shows_the_unpicked_category_error_in_bengali()
    {
        await db.CreateStore().Initialize();
        using var scope = new CultureScope("bn");
        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "খরচের ধরন");

        await host.TypeCategoryAsync(rootId, "চা নাস্তা");
        await host.LeaveCategoryAsync(rootId, byTab: true);
        Assert.Contains("তালিকা থেকে একটি খরচের ধরন বেছে নিন, অথবা নতুন ধরন যোগ করুন।", await host.GetTextAsync(rootId));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Pressing_anywhere_in_the_open_list_keeps_focus_in_the_field()
    {
        await db.CreateStore().Initialize();
        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");
        await host.OpenCategoriesAsync(rootId);

        var list = await host.GetAttributesAsync(rootId, "category-list");
        Assert.NotNull(list);
        Assert.Equal("True", list["__internal_preventDefault_onmousedown"]);
    }

    [Theory]
    [InlineData("en", "Search or pick")]
    [InlineData("bn", "খুঁজুন বা বেছে নিন")]
    public async Task The_empty_category_field_hints_that_it_can_be_searched(string culture, string placeholder)
    {
        await db.CreateStore().Initialize();
        using var scope = new CultureScope(culture);
        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, culture == "en" ? "Record expense" : "খরচের ধরন");

        var field = (await host.GetAttributesAsync(rootId, "category"))!;
        Assert.Equal(placeholder, field["placeholder"]);
        Assert.Equal("", field["value"]);
    }

    [Fact]
    public async Task An_old_free_text_label_stays_selectable_and_is_kept_when_saving()
    {
        await db.CreateStore().Initialize();
        var bazarId = Mirpur.OpeningEvents().First().Expense.Id;
        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazarId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Save correction");

        await host.OpenCategoriesAsync(rootId);
        var listed = await host.WaitForTextAsync(rootId, "+ Add a new category");
        Assert.Contains("Friday bazar", listed);
        Assert.DoesNotContain("original", listed);
        Assert.Contains("Bazar (groceries)", listed);

        await host.SetInputAsync(rootId, "Amount in taka", "1003");
        await host.SubmitFormAsync(rootId);
        Assert.Equal("http://localhost/groups/1", nav.Uri);

        var book = await db.CreateStore().Read(1);
        var bazar = book!.Ledger.Expenses.Single(e => e.Expense.Id == bazarId);
        Assert.Equal(2, bazar.Revision);
        Assert.Equal("Friday bazar", bazar.Expense.Label);
        Assert.Empty(await db.CreateStore().Categories(1));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task An_invisible_category_name_is_refused_and_never_picked_for_empty_text()
    {
        await db.CreateStore().Initialize();
        // A row saved before the store refused invisible names.
        await using (var context = await db.Factory.CreateDbContextAsync())
        {
            context.Categories.Add(new CategoryRow { HouseId = 1, Name = "\u200D" });
            await context.SaveChangesAsync();
        }
        var bazarId = Mirpur.OpeningEvents().First().Expense.Id;
        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazarId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Save correction");

        // Typing only a joiner and leaving keeps the expense's category instead of the invisible row.
        await host.TypeCategoryAsync(rootId, "\u200C");
        await host.LeaveCategoryAsync(rootId, byTab: true);
        Assert.Equal("Friday bazar", (await host.GetAttributesAsync(rootId, "category"))!["value"]);

        // Adding a name of only joiners shows the store's message and saves nothing.
        await host.StartCustomCategoryAsync(rootId, "\u200C\u200D");
        await host.ClickAsync(await host.FindButtonClickHandlerAsync(rootId, "Add"));
        Assert.Contains("Give the new category a name.", await host.GetTextAsync(rootId));
        Assert.Equal(["\u200D"], await db.CreateStore().Categories(1));
        Assert.Empty(host.UnhandledExceptions);
    }

    private const string PendingAdd = "Add the new category, or cancel it, before saving.";

    private async Task<(TestNavigationManager Nav, BlazorTestHost Host, int RootId, Guid BazarId)> EditBazarAsync(GatedDbContextFactory? gated = null, string ready = "Save correction")
    {
        await db.CreateStore().Initialize();
        var bazarId = Mirpur.OpeningEvents().First().Expense.Id;
        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazarId}");
        var host = gated is null ? db.CreateHost(nav) : db.CreateHost(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, ready);
        return (nav, host, rootId, bazarId);
    }

    private async Task<(int Revision, string Label)> Bazar(Guid bazarId)
    {
        var book = await db.CreateStore().Read(1);
        var bazar = book!.Ledger.Expenses.Single(e => e.Expense.Id == bazarId);
        return (bazar.Revision, bazar.Expense.Label);
    }

    [Fact]
    public async Task An_open_new_category_field_blocks_saving_until_the_name_is_added()
    {
        var (nav, host, rootId, bazarId) = await EditBazarAsync();
        await using var _ = host;
        var editUri = nav.Uri;

        await host.StartCustomCategoryAsync(rootId, "Murgi");
        await host.SubmitFormAsync(rootId);
        Assert.Equal(editUri, nav.Uri);
        Assert.Contains(PendingAdd, await host.GetTextAsync(rootId));
        Assert.Equal((1, "Friday bazar"), await Bazar(bazarId));
        Assert.Empty(await db.CreateStore().Categories(1));

        await host.ClickAsync(await host.FindButtonClickHandlerAsync(rootId, "Add"));
        Assert.DoesNotContain(PendingAdd, await host.GetTextAsync(rootId));
        await host.SubmitFormAsync(rootId);
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Equal((2, "Murgi"), await Bazar(bazarId));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task A_failed_add_keeps_blocking_saving_until_cancelled()
    {
        var (nav, host, rootId, bazarId) = await EditBazarAsync();
        await using var _ = host;
        var editUri = nav.Uri;

        await host.StartCustomCategoryAsync(rootId, "category:gas");
        await host.ClickAsync(await host.FindButtonClickHandlerAsync(rootId, "Add"));
        Assert.Contains("A category name cannot start with \"category:\".", await host.GetTextAsync(rootId));
        await host.SubmitFormAsync(rootId);
        Assert.Equal(editUri, nav.Uri);
        Assert.Contains(PendingAdd, await host.GetTextAsync(rootId));
        Assert.Equal((1, "Friday bazar"), await Bazar(bazarId));

        await host.ClickAsync(await host.FindButtonClickHandlerAsync(rootId, "Cancel"));
        Assert.DoesNotContain(PendingAdd, await host.GetTextAsync(rootId));
        await host.SubmitFormAsync(rootId);
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Equal((2, "Friday bazar"), await Bazar(bazarId));
        Assert.Empty(await db.CreateStore().Categories(1));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Saving_while_a_new_category_is_still_being_added_is_blocked()
    {
        var gated = new GatedDbContextFactory(db.Factory);
        var (nav, host, rootId, bazarId) = await EditBazarAsync(gated);
        await using var _ = host;
        var editUri = nav.Uri;

        await host.StartCustomCategoryAsync(rootId, "Murgi");
        var add = await host.FindButtonClickHandlerAsync(rootId, "Add");
        var (addEntered, releaseAdd) = gated.EnqueueGate();
        var adding = host.ClickAsync(add);
        await addEntered.WaitAsync(TimeSpan.FromSeconds(5));

        await host.SubmitFormAsync(rootId);
        Assert.Equal(editUri, nav.Uri);
        Assert.Contains(PendingAdd, await host.GetTextAsync(rootId));
        Assert.Equal((1, "Friday bazar"), await Bazar(bazarId));

        releaseAdd.SetResult();
        await adding.WaitAsync(TimeSpan.FromSeconds(5));
        await host.SubmitFormAsync(rootId);
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Equal((2, "Murgi"), await Bazar(bazarId));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Bengali_explains_that_the_new_category_must_be_added_first()
    {
        using var scope = new CultureScope("bn");
        var (_, host, rootId, bazarId) = await EditBazarAsync(ready: "খরচ ঠিক করুন");
        await using var _ = host;

        await host.StartCustomCategoryAsync(rootId, "মুরগি");
        await host.SubmitFormAsync(rootId);
        Assert.Contains("সেভ করার আগে নতুন ধরনটি যোগ করুন, অথবা বাদ দিন।", await host.GetTextAsync(rootId));
        Assert.Equal((1, "Friday bazar"), await Bazar(bazarId));
        Assert.Empty(host.UnhandledExceptions);
    }
}
