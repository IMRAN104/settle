using Settle.Domain;
using Settle.Web.Components;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public sealed class UiFlowTests : IDisposable
{
    private readonly TempDatabase db = new("settle-ui");

    public void Dispose() => db.Dispose();

    [Fact]
    public async Task Edit_correction_route_prefills_saves_revision_two_and_updates_balances()
    {
        await db.CreateStore().Initialize();
        var bazarId = Mirpur.OpeningEvents().First().Expense.Id;

        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazarId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();

        var editText = await host.WaitForTextAsync(rootId, "Save correction");
        Assert.Contains("Correct expense", editText);
        Assert.Contains("Saving adds revision 2 to the ledger.", editText);

        await host.SetInputAsync(rootId, "Amount in taka", "1003");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        var groupText = await host.WaitForTextAsync(rootId, "Revision 2");
        Assert.Contains("Mirpur Mess", groupText);
        Assert.Contains("1003.00", groupText);

        var book = await db.CreateStore().Read(1);
        Assert.NotNull(book);
        var bazar = book.Ledger.Expenses.First(e => e.Expense.Id == bazarId);
        Assert.Equal(2, bazar.Revision);
        Assert.Equal(100300, bazar.Expense.Total);
        Assert.Equal(6566, book.Ledger.Balances[2]);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Navigating_from_edit_to_new_clears_expense_id()
    {
        await db.CreateStore().Initialize();
        var bazarId = Mirpur.OpeningEvents().First().Expense.Id;

        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazarId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Correct expense", await host.WaitForTextAsync(rootId, "Save correction"));

        await host.NavigateAsync(nav, "http://localhost/groups/1/new");
        var newText = await host.WaitForTextAsync(rootId, "Record expense");
        Assert.Contains("Add expense", newText);
        Assert.DoesNotContain("Saving adds revision", newText);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_shows_unavailable_for_missing_expense_or_missing_group()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{Guid.NewGuid()}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Expense unavailable", await host.WaitForTextAsync(rootId, "Expense unavailable"));

        await host.NavigateAsync(nav, "http://localhost/groups/999/new");
        Assert.Contains("Expense unavailable", await host.WaitForTextAsync(rootId, "Expense unavailable"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_switches_split_modes_and_toggles_member_inclusion()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.SetInputAsync(rootId, "Split by", SplitMode.Shares.ToString());
        Assert.Contains("Shares", await host.WaitForTextAsync(rootId, "Shares"));

        await host.SetInputAsync(rootId, "Split by", SplitMode.Percent.ToString());
        Assert.Contains("Percent", await host.WaitForTextAsync(rootId, "Percent"));

        await host.SetInputAsync(rootId, "Split by", SplitMode.Exact.ToString());
        Assert.Contains("Taka", await host.WaitForTextAsync(rootId, "Taka"));

        await host.SetInputAsync(rootId, "Hasan", false);
        Assert.Equal(0UL, await host.FindControlByAriaLabelAsync(rootId, "Hasan Taka"));

        await host.SetInputAsync(rootId, "What was it for?", "Exact dinner");
        await host.SetInputAsync(rootId, "Amount in taka", "600");
        await host.SetAriaInputAsync(rootId, "Imran Taka", "300");
        await host.SetAriaInputAsync(rootId, "Rafi Taka", "200");
        await host.SetAriaInputAsync(rootId, "Nabil Taka", "100");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        await host.WaitForTextAsync(rootId, "Exact dinner");

        var book = await db.CreateStore().Read(1);
        var dinner = book!.Ledger.Expenses.Single(e => e.Expense.Label == "Exact dinner").Expense;
        Assert.Equal(SplitMode.Exact, dinner.Mode);
        Assert.Equal(new Portion[] { new(1, 30000), new(2, 20000), new(3, 10000) }, dinner.Parts);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Home_creates_a_new_group_and_navigates_to_it()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Mirpur Mess");

        await host.SetInputAsync(rootId, "Group name", "Banani flat");
        await host.SetInputAsync(rootId, "Members, separated by commas", "Asha, Bina");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/2", nav.Uri);
        var text = await host.WaitForTextAsync(rootId, "Banani flat");
        Assert.Contains("Asha", text);
        Assert.Contains("Bina", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Home_shows_validation_error_for_single_member_and_allows_corrected_resubmit()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Mirpur Mess");

        await host.SetInputAsync(rootId, "Group name", "Solo");
        await host.SetInputAsync(rootId, "Members, separated by commas", "Imran");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/", nav.Uri);
        var errText = await host.WaitForTextAsync(rootId, "at least two different member names");
        Assert.Contains("Give the group a name and enter at least two different member names.", errText);

        await host.SetInputAsync(rootId, "Members, separated by commas", "Imran, Rafi");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/2", nav.Uri);
        Assert.Contains("Solo", await host.WaitForTextAsync(rootId, "Solo"));
        Assert.Empty(host.UnhandledExceptions);
    }
}
