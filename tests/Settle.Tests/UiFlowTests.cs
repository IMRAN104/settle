using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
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
    public async Task Edit_correction_prefills_exact_split_with_excluded_member()
    {
        var store = db.CreateStore();
        await store.Initialize();
        var expenseId = Guid.NewGuid();
        await store.Append(1, new(1, DateTimeOffset.UnixEpoch,
            new(expenseId, "Shared cab", 1, 50000, SplitMode.Exact, [new(1, 20000), new(2, 30000)])));

        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{expenseId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        var text = await host.WaitForTextAsync(rootId, "Save correction");
        Assert.Contains("Taka", text);
        Assert.NotEqual(0UL, await host.FindControlByAriaLabelAsync(rootId, "Imran Taka"));
        Assert.NotEqual(0UL, await host.FindControlByAriaLabelAsync(rootId, "Rafi Taka"));
        Assert.Equal(0UL, await host.FindControlByAriaLabelAsync(rootId, "Nabil Taka"));
        Assert.Equal(0UL, await host.FindControlByAriaLabelAsync(rootId, "Hasan Taka"));

        await host.SetInputAsync(rootId, "Amount in taka", "550");
        await host.SetAriaInputAsync(rootId, "Rafi Taka", "350");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        await host.WaitForTextAsync(rootId, "550.00");

        var book = await store.Read(1);
        var cab = book!.Ledger.Expenses.Single(e => e.Expense.Id == expenseId);
        Assert.Equal(2, cab.Revision);
        Assert.Equal(new Portion[] { new(1, 20000), new(2, 35000) }, cab.Expense.Parts);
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

    [Fact]
    public async Task Edit_catches_invalid_amount_and_allows_corrected_resubmit()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.SetInputAsync(rootId, "What was it for?", "Tea");
        await host.SetInputAsync(rootId, "Amount in taka", "bad");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1/new", nav.Uri);
        Assert.Contains("Enter a positive amount with up to two decimal places.",
            await host.WaitForTextAsync(rootId, "Enter a positive amount"));
        Assert.False(await host.IsButtonDisabledAsync(rootId, "Record expense"));

        await host.SetInputAsync(rootId, "Amount in taka", "50");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Contains("Tea", await host.WaitForTextAsync(rootId, "Tea"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_catches_conflict_stays_on_page_and_reenables_submit()
    {
        var store = db.CreateStore();
        await store.Initialize();
        var bazar = Mirpur.OpeningEvents().First();

        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazar.Expense.Id}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Save correction");

        await store.Append(1, bazar with { Revision = 2, Expense = bazar.Expense with { Total = 95000 } });

        await host.SetInputAsync(rootId, "Amount in taka", "980");
        await host.SubmitFormAsync(rootId);

        Assert.Equal($"http://localhost/groups/1/edit/{bazar.Expense.Id}", nav.Uri);
        Assert.Contains("Someone changed this expense. Reopen it to see the latest version.",
            await host.WaitForTextAsync(rootId, "Someone changed this expense."));
        Assert.False(await host.IsButtonDisabledAsync(rootId, "Save correction"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_catches_overflow_and_allows_subsequent_valid_submit()
    {
        var store = db.CreateStore();
        await store.Initialize();
        var groupId = await store.Create("Huge ledger", "Asha, Bina");
        await store.Append(groupId, new(1, DateTimeOffset.UnixEpoch,
            new(new Guid(1, 0, 0, new byte[8]), "Big 1", 1, Allocator.MaxTotal, SplitMode.Equal, [new(2, 1)])));
        await store.Append(groupId, new(1, DateTimeOffset.UnixEpoch,
            new(new Guid(2, 0, 0, new byte[8]), "Big 2", 1, Allocator.MaxTotal, SplitMode.Equal, [new(2, 1)])));

        var nav = new TestNavigationManager($"http://localhost/groups/{groupId}/new");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.SetInputAsync(rootId, "What was it for?", "Tip over");
        await host.SetInputAsync(rootId, "Amount in taka", "10");
        await host.SubmitFormAsync(rootId);

        Assert.Equal($"http://localhost/groups/{groupId}/new", nav.Uri);
        Assert.Contains("This entry would take a ledger amount outside the supported range.",
            await host.WaitForTextAsync(rootId, "outside the supported range"));
        Assert.False(await host.IsButtonDisabledAsync(rootId, "Record expense"));

        await host.SetInputAsync(rootId, "Bina", false);
        await host.SubmitFormAsync(rootId);

        Assert.Equal($"http://localhost/groups/{groupId}", nav.Uri);
        Assert.Contains("Tip over", await host.WaitForTextAsync(rootId, "Tip over"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_discards_redirect_when_round_tripping_reused_instance_during_save()
    {
        var secondId = await db.SeedTwoGroupsAsync();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        var gated = new GatedDbContextFactory(db.Factory);
        await using var host = db.CreateHost(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.SetInputAsync(rootId, "What was it for?", "Roundtrip bill");
        await host.SetInputAsync(rootId, "Amount in taka", "200");
        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);

        var (appendEntered, releaseAppend) = gated.EnqueueGate();
        var saveTask = host.SubmitFormAsync(submitHandler);
        await appendEntered.WaitAsync(TimeSpan.FromSeconds(5));

        await host.NavigateAsync(nav, $"http://localhost/groups/{secondId}/new");
        await host.WaitForTextAsync(rootId, "Dhanmondi flat");

        await host.NavigateAsync(nav, "http://localhost/groups/1/new");
        await host.WaitForTextAsync(rootId, "Mirpur Mess");
        Assert.Equal("http://localhost/groups/1/new", nav.Uri);

        releaseAppend.SetResult();
        await saveTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("http://localhost/groups/1/new", nav.Uri);
        var groupA = await db.CreateStore().Read(1);
        Assert.Contains(groupA!.Ledger.Expenses, e => e.Expense.Label == "Roundtrip bill");
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_suppresses_error_alert_when_failing_save_finishes_after_navigating_away()
    {
        var secondId = await db.SeedTwoGroupsAsync();
        var bazar = Mirpur.OpeningEvents().First();

        var nav = new TestNavigationManager($"http://localhost/groups/1/edit/{bazar.Expense.Id}");
        var gated = new GatedDbContextFactory(db.Factory);
        await using var host = db.CreateHost(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Save correction");

        await db.CreateStore().Append(1, bazar with { Revision = 2, Expense = bazar.Expense with { Total = 95000 } });

        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);
        var (appendEntered, releaseAppend) = gated.EnqueueGate();
        var saveTask = host.SubmitFormAsync(submitHandler);
        await appendEntered.WaitAsync(TimeSpan.FromSeconds(5));

        await host.NavigateAsync(nav, $"http://localhost/groups/{secondId}/new");
        await host.WaitForTextAsync(rootId, "Dhanmondi flat");

        releaseAppend.SetResult();
        await saveTask.WaitAsync(TimeSpan.FromSeconds(5));

        var currentText = await host.GetTextAsync(rootId);
        Assert.Equal($"http://localhost/groups/{secondId}/new", nav.Uri);
        Assert.Contains("Dhanmondi flat", currentText);
        Assert.DoesNotContain("Someone changed this expense", currentText);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_ignores_double_submit_while_save_is_in_flight()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        var gated = new GatedDbContextFactory(db.Factory);
        await using var host = db.CreateHost(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.SetInputAsync(rootId, "What was it for?", "Once only");
        await host.SetInputAsync(rootId, "Amount in taka", "120");
        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);

        var (appendEntered, releaseAppend) = gated.EnqueueGate();
        var firstSave = host.SubmitFormAsync(submitHandler);
        await appendEntered.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await host.IsButtonDisabledAsync(rootId, "Record expense"));

        await host.SubmitFormAsync(rootId);

        releaseAppend.SetResult();
        await firstSave.WaitAsync(TimeSpan.FromSeconds(5));

        var group = await db.CreateStore().Read(1);
        Assert.Single(group!.Ledger.Expenses, e => e.Expense.Label == "Once only");
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Group_renders_unavailable_empty_state_and_greedy_caption()
    {
        var store = db.CreateStore();
        await store.Initialize();
        var emptyId = await store.Create("Empty house", "Asha, Bina");
        var largeId = await store.Create("Ten house", "M1, M2, M3, M4, M5, M6, M7, M8, M9, M10");
        await store.Append(largeId, new(1, DateTimeOffset.UnixEpoch,
            new(Guid.NewGuid(), "Big dinner", 1, 10000, SplitMode.Equal,
                Enumerable.Range(1, 10).Select(m => new Portion(m, 1)).ToArray())));

        var nav = new TestNavigationManager("http://localhost/groups/999");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Group unavailable", await host.WaitForTextAsync(rootId, "Group unavailable"));

        await host.NavigateAsync(nav, $"http://localhost/groups/{emptyId}");
        var emptyText = await host.WaitForTextAsync(rootId, "Empty house");
        Assert.Contains("No expenses recorded yet.", emptyText);
        Assert.Contains("Fewest transfers for this group.", emptyText);
        Assert.Contains("Everyone is settled.", emptyText);

        await host.NavigateAsync(nav, $"http://localhost/groups/{largeId}");
        var largeText = await host.WaitForTextAsync(rootId, "Ten house");
        Assert.Contains("Largest balances matched first.", largeText);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Group_renders_pre_upgrade_zero_equal_portion_expense_and_allows_editing_it()
    {
        var store = db.CreateStore();
        await store.Initialize();
        var groupId = await store.Create("Legacy flat", "Asha, Bina");
        var legacyId = Guid.NewGuid();
        var longLabel = new string('L', Ledger.MaxLabelLength + 1);
        var legacyEvent = new LedgerEvent(1, new DateTimeOffset(2025, 1, 10, 12, 0, 0, TimeSpan.Zero),
            new(legacyId, longLabel, 1, 10000, SplitMode.Equal, [new(1, 1), new(2, 0)]));

        await using (var context = await db.Factory.CreateDbContextAsync())
        {
            context.Bills.Add(BillRow.From(groupId, legacyEvent));
            await context.SaveChangesAsync();
        }

        var nav = new TestNavigationManager($"http://localhost/groups/{groupId}");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();

        var groupText = await host.WaitForTextAsync(rootId, "Legacy flat");
        Assert.DoesNotContain("Something went wrong", groupText);
        Assert.Contains(longLabel, groupText);
        Assert.Contains("Asha 50.00", groupText);
        Assert.Contains("Bina 50.00", groupText);
        Assert.Empty(host.UnhandledExceptions);

        await host.NavigateAsync(nav, $"http://localhost/groups/{groupId}/edit/{legacyId}");
        await host.WaitForTextAsync(rootId, "Save correction");
        await host.SetInputAsync(rootId, "What was it for?", "Fixed legacy");
        await host.SubmitFormAsync(rootId);

        Assert.Equal($"http://localhost/groups/{groupId}", nav.Uri);
        var updatedText = await host.WaitForTextAsync(rootId, "Fixed legacy");
        Assert.Contains("Revision 2", updatedText);
        Assert.Contains("Asha 50.00", updatedText);
        Assert.Contains("Bina 50.00", updatedText);

        var updated = await store.Read(groupId);
        var repaired = Assert.Single(updated!.Ledger.Expenses);
        Assert.Equal(2, repaired.Revision);
        Assert.Equal("Fixed legacy", repaired.Expense.Label);
        Assert.Equal(new Portion[] { new(1, 1), new(2, 1) }, repaired.Expense.Parts);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Explain_renders_unavailable_and_member_entries()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/balances/99");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Member unavailable", await host.WaitForTextAsync(rootId, "Member unavailable"));

        await host.NavigateAsync(nav, "http://localhost/groups/999/balances/1");
        Assert.Contains("Member unavailable", await host.WaitForTextAsync(rootId, "Member unavailable"));

        await host.NavigateAsync(nav, "http://localhost/groups/1/balances/2");
        var text = await host.WaitForTextAsync(rootId, "Rafi's balance");
        Assert.Contains("Tk 66.66", text);
        Assert.Contains("Friday bazar", text);
        Assert.Contains("-333.34", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Routes_renders_not_found_for_unknown_path()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/no-such-route");
        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Page missing", await host.WaitForTextAsync(rootId, "Page missing"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Home_ignores_double_submit_and_disables_button_while_create_is_in_flight()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/");
        var gated = new GatedDbContextFactory(db.Factory);
        await using var host = db.CreateHost(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Mirpur Mess");

        await host.SetInputAsync(rootId, "Group name", "Single House");
        await host.SetInputAsync(rootId, "Members, separated by commas", "Asha, Bina");
        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);

        var (createEntered, releaseCreate) = gated.EnqueueGate();
        var firstCreate = host.SubmitFormAsync(submitHandler);
        await createEntered.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await host.IsButtonDisabledAsync(rootId, "Create group"));

        await host.SubmitFormAsync(rootId);

        releaseCreate.SetResult();
        await firstCreate.WaitAsync(TimeSpan.FromSeconds(5));

        var houses = await db.CreateStore().List();
        Assert.Single(houses, h => h.Name == "Single House");
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Home_skips_redirect_when_user_navigates_away_during_create()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/");
        var gated = new GatedDbContextFactory(db.Factory);
        await using var host = db.CreateHost(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Mirpur Mess");

        await host.SetInputAsync(rootId, "Group name", "Late House");
        await host.SetInputAsync(rootId, "Members, separated by commas", "Asha, Bina");
        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);

        var (createEntered, releaseCreate) = gated.EnqueueGate();
        var createTask = host.SubmitFormAsync(submitHandler);
        await createEntered.WaitAsync(TimeSpan.FromSeconds(5));

        await host.NavigateAsync(nav, "http://localhost/groups/1");
        await host.WaitForTextAsync(rootId, "Add expense");
        Assert.Equal("http://localhost/groups/1", nav.Uri);

        releaseCreate.SetResult();
        await createTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Contains("Mirpur Mess", await host.GetTextAsync(rootId));
        var houses = await db.CreateStore().List();
        Assert.Contains(houses, h => h.Name == "Late House");
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Home_catches_storage_error_preserves_form_and_allows_retry()
    {
        await db.CreateStore().Initialize();

        var shouldFail = true;
        var interceptor = new FailInsertInterceptor("Houses", () => shouldFail, () => new SqliteException("database is locked", 5));
        var nav = new TestNavigationManager("http://localhost/");
        await using var host = db.CreateHost(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Mirpur Mess");

        await host.SetInputAsync(rootId, "Group name", "Retry Flat");
        await host.SetInputAsync(rootId, "Members, separated by commas", "Asha, Bina");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/", nav.Uri);
        var errText = await host.WaitForTextAsync(rootId, "Could not save right now. Try again.");
        Assert.DoesNotContain("Something went wrong", errText);
        Assert.False(await host.IsButtonDisabledAsync(rootId, "Create group"));

        shouldFail = false;
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/2", nav.Uri);
        Assert.Contains("Retry Flat", await host.WaitForTextAsync(rootId, "Retry Flat"));
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Edit_catches_storage_error_preserves_form_and_allows_retry()
    {
        await db.CreateStore().Initialize();

        var shouldFail = true;
        var interceptor = new FailInsertInterceptor("Bills", () => shouldFail, () => new SqliteException("database or disk is full", 13));
        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        await using var host = db.CreateHost(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();
        await host.WaitForTextAsync(rootId, "Record expense");

        await host.SetInputAsync(rootId, "What was it for?", "Retry Bill");
        await host.SetInputAsync(rootId, "Amount in taka", "250");
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1/new", nav.Uri);
        var errText = await host.WaitForTextAsync(rootId, "Could not save right now. Try again.");
        Assert.DoesNotContain("Something went wrong", errText);
        Assert.False(await host.IsButtonDisabledAsync(rootId, "Record expense"));

        shouldFail = false;
        await host.SubmitFormAsync(rootId);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Contains("Retry Bill", await host.WaitForTextAsync(rootId, "Retry Bill"));
        Assert.Empty(host.UnhandledExceptions);
    }

    private sealed class FailInsertInterceptor(string table, Func<bool> shouldFail, Func<Exception> createException)
        : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (shouldFail() &&
                command.CommandText.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains(table, StringComparison.OrdinalIgnoreCase))
                throw createException();
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (shouldFail() &&
                command.CommandText.Contains("INSERT INTO", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains(table, StringComparison.OrdinalIgnoreCase))
                throw createException();
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
