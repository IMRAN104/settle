using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Settle.Web.Components;
using Xunit;

namespace Settle.Tests;

public sealed class RoutesTests : IDisposable
{
    private readonly TempDatabase db = new("settle-routes");

    public void Dispose() => db.Dispose();

    [Fact]
    public async Task Navigating_away_from_a_failing_group_page_renders_the_destination_without_retrying_the_old_page()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1");
        var failures = 0;
        var interceptor = new FailGroupCommandInterceptor(1, () => true, () => failures++);

        await using var host = db.CreateHost(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();

        Assert.Contains("Something went wrong", await host.WaitForTextAsync(rootId, "Something went wrong"));
        Assert.Equal(1, failures);

        await host.NavigateAsync(nav, "http://localhost/");

        var text = await host.WaitForTextAsync(rootId, "Mirpur Mess");
        Assert.Contains("Group books", text);
        Assert.Contains("Mirpur Mess", text);
        Assert.DoesNotContain("Something went wrong", text);
        Assert.Equal(1, failures);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Navigating_between_different_group_ids_replaces_a_failed_boundary()
    {
        var seed = db.CreateStore();
        await seed.Initialize();
        var secondId = await seed.Create("Uttara flat", "Asha, Bina");

        var nav = new TestNavigationManager("http://localhost/groups/1");
        var failures = 0;
        var interceptor = new FailGroupCommandInterceptor(1, () => true, () => failures++);

        await using var host = db.CreateHost(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();

        Assert.Contains("Something went wrong", await host.WaitForTextAsync(rootId, "Something went wrong"));
        Assert.Equal(1, failures);

        await host.NavigateAsync(nav, $"http://localhost/groups/{secondId}");

        var text = await host.WaitForTextAsync(rootId, "Uttara flat");
        Assert.Contains("Uttara flat", text);
        Assert.DoesNotContain("Something went wrong", text);
        Assert.Equal(1, failures);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Try_again_recovers_the_current_boundary_in_place()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1");
        var shouldFail = true;
        var interceptor = new FailGroupCommandInterceptor(1, () =>
        {
            if (!shouldFail) return false;
            shouldFail = false;
            return true;
        }, () => { });

        await using var host = db.CreateHost(nav, interceptor);
        var rootId = await host.MountAsync<Routes>();

        Assert.Contains("Something went wrong", await host.WaitForTextAsync(rootId, "Something went wrong"));

        var retryHandlerId = await host.FindButtonClickHandlerAsync(rootId, "Try again");
        Assert.NotEqual(0UL, retryHandlerId);
        await host.ClickAsync(retryHandlerId);

        var text = await host.WaitForTextAsync(rootId, "Add expense");
        Assert.Equal("http://localhost/groups/1", nav.Uri);
        Assert.Contains("Mirpur Mess", text);
        Assert.Contains("Settle up", text);
        Assert.DoesNotContain("Something went wrong", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Saving_an_expense_and_navigating_away_keeps_the_new_page_and_records_the_expense()
    {
        var secondId = await db.SeedTwoGroupsAsync();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");
        var gated = new GatedDbContextFactory(db.Factory);

        await using var host = db.CreateHost(nav, gated);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Record expense", await host.WaitForTextAsync(rootId, "Record expense"));

        var labelHandler = await host.FindInputChangeHandlerAsync(rootId, "What was it for?");
        Assert.NotEqual(0UL, labelHandler);
        await host.ChangeInputAsync(labelHandler, "Internet bill");

        var amountHandler = await host.FindInputChangeHandlerAsync(rootId, "Amount in taka");
        Assert.NotEqual(0UL, amountHandler);
        await host.ChangeInputAsync(amountHandler, "600");

        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);
        Assert.NotEqual(0UL, submitHandler);

        var (appendEntered, releaseAppend) = gated.EnqueueGate();
        var saveTask = host.SubmitFormAsync(submitHandler);
        await appendEntered.WaitAsync(TimeSpan.FromSeconds(5));

        var destination = $"http://localhost/groups/{secondId}";
        await host.NavigateAsync(nav, destination);
        var groupBText = await host.WaitForTextAsync(rootId, "Dhanmondi flat");
        Assert.Contains("Tania", groupBText);
        Assert.Equal(destination, nav.Uri);

        releaseAppend.SetResult();
        await saveTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(destination, nav.Uri);
        var currentText = await host.GetTextAsync(rootId);
        Assert.Contains("Dhanmondi flat", currentText);
        Assert.DoesNotContain("Mirpur Mess", currentText);

        var verify = db.CreateStore();
        var groupA = await verify.Read(1);
        var groupB = await verify.Read(secondId);
        Assert.NotNull(groupA);
        Assert.NotNull(groupB);
        Assert.Contains(groupA.Ledger.Expenses, e => e.Expense.Label == "Internet bill" && e.Expense.Total == 60000);
        Assert.DoesNotContain(groupB.Ledger.Expenses, e => e.Expense.Label == "Internet bill");
        Assert.Empty(host.UnhandledExceptions);
    }

    [Fact]
    public async Task Saving_an_expense_while_active_navigates_to_the_group_page()
    {
        await db.CreateStore().Initialize();

        var nav = new TestNavigationManager("http://localhost/groups/1/new");

        await using var host = db.CreateHost(nav);
        var rootId = await host.MountAsync<Routes>();
        Assert.Contains("Record expense", await host.WaitForTextAsync(rootId, "Record expense"));

        var labelHandler = await host.FindInputChangeHandlerAsync(rootId, "What was it for?");
        Assert.NotEqual(0UL, labelHandler);
        await host.ChangeInputAsync(labelHandler, "Water filter");

        var amountHandler = await host.FindInputChangeHandlerAsync(rootId, "Amount in taka");
        Assert.NotEqual(0UL, amountHandler);
        await host.ChangeInputAsync(amountHandler, "400");

        var submitHandler = await host.FindFormSubmitHandlerAsync(rootId);
        Assert.NotEqual(0UL, submitHandler);
        await host.SubmitFormAsync(submitHandler);

        Assert.Equal("http://localhost/groups/1", nav.Uri);
        var text = await host.WaitForTextAsync(rootId, "Water filter");
        Assert.Contains("Mirpur Mess", text);
        Assert.Contains("Water filter", text);
        Assert.Empty(host.UnhandledExceptions);
    }

    private sealed class FailGroupCommandInterceptor(int failingGroupId, Func<bool> shouldFail, Action onFail)
        : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("WHERE", StringComparison.OrdinalIgnoreCase) &&
                command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, failingGroupId)) &&
                shouldFail())
            {
                onFail();
                throw new InvalidOperationException($"Persistent failure for group {failingGroupId}.");
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
