using Settle.Web.Components;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public sealed class BengaliUiTests : IDisposable
{
    private readonly TempDatabase db = new("settle-bn");
    private readonly CultureScope culture = new("bn");

    public void Dispose()
    {
        culture.Dispose();
        db.Dispose();
    }

    [Fact]
    public async Task Group_page_reads_like_a_mess_khata_with_bengali_digits()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();

        var text = await host.WaitForTextAsync(rootId, "Mirpur Mess");
        Assert.Contains("খরচ লিখুন", text);
        Assert.Contains("কে দিয়েছে", text);
        Assert.Contains("কার কত পাওনা-দেনা", text);
        Assert.Contains("হিসাব মেটানো", text);
        Assert.Contains("সমান ভাগ", text);
        Assert.Contains("রিভিশন ১", text);
        Assert.Contains("১,০০০.০০", text);
        Assert.Contains("Friday bazar", text);
        Assert.DoesNotContain("Paid by", text);
        Assert.DoesNotContain("1000.00", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Balance_history_shows_bengali_dates_and_amounts()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/balances/2");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();

        var text = await host.WaitForTextAsync(rootId, "Rafi-এর হিসাব");
        // Seeded at 12:00 UTC, which is 6 pm in Dhaka.
        Assert.Contains("১ জানুয়ারী ২০২৬, সন্ধ্যা ৬:০০", text);
        Assert.DoesNotContain("UTC", text);
        Assert.Contains("৬৬.৬৬ টাকা", text);
        Assert.DoesNotContain("2026-01-01", text);
    }

    [Fact]
    public async Task Expense_typed_with_bengali_digits_is_saved()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "খরচ লিখে রাখুন");

        await host.ChooseCategoryAsync(rootId, "Murgi", "যোগ করুন");
        await host.SetInputAsync(rootId, "কত টাকা", "৪০০.৫০");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        await host.WaitForTextAsync(rootId, "৪০০.৫০");
        var book = await db.CreateStore().Read(1);
        Assert.Equal(40050, book!.Ledger.Expenses.Single(e => e.Expense.Label == "Murgi").Expense.Total);
    }

    [Fact]
    public async Task Validation_messages_are_shown_in_bengali()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "খরচ লিখে রাখুন");

        await host.ChooseCategoryAsync(rootId, "Dal", "যোগ করুন");
        await host.SetInputAsync(rootId, "কত টাকা", "১.২৩৪");
        await host.SubmitFormAsync(rootId);

        var text = await host.WaitForTextAsync(rootId, "দশমিকের পরে দুই ঘরের বেশি না");
        Assert.DoesNotContain("Enter a positive amount", text);
        Assert.Equal("http://localhost/groups/1/new", nav.Uri);
    }

    [Fact]
    public async Task Creating_a_group_with_too_few_members_explains_why_in_bengali()
    {
        await db.CreateStore().Initialize();
        var nav = new TestNavigationManager("http://localhost/");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "নতুন খাতা খুলুন");

        await host.SetInputAsync(rootId, "মেস বা গ্রুপের নাম", "Farmgate Mess");
        await host.SetInputAsync(rootId, "মেম্বারদের নাম, কমা দিয়ে আলাদা করে", "Sakib");
        await host.SubmitFormAsync(rootId);

        await host.WaitForTextAsync(rootId, "অন্তত দুইজন আলাদা মেম্বারের নাম লিখুন");
        Assert.Equal("http://localhost/", nav.Uri);
    }
}
