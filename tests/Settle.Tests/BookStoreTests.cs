using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Settle.Domain;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public sealed class BookStoreTests : IDisposable
{
    private readonly TempDatabase db = new("settle");
    private readonly BookStore store;

    public BookStoreTests() => store = db.CreateStore();

    public void Dispose() => db.Dispose();

    private static LedgerEvent Correction(LedgerEvent item, int revision, long total) =>
        item with { Revision = revision, Expense = item.Expense with { Total = total } };

    [Fact]
    public async Task Initialize_seeds_Mirpur_once()
    {
        await store.Initialize();
        await store.Initialize();
        var house = Assert.Single(await store.List());
        Assert.Equal(Mirpur.Members, house.People);
        var book = await store.Read(house.Id);
        Assert.NotNull(book);
        Assert.Equal(3, book.Ledger.Expenses.Count());
        Assert.Equal(80000, book.Ledger.Balances[1]);
    }

    [Theory]
    [InlineData("", "Imran, Rafi")]
    [InlineData("   ", "Imran, Rafi")]
    [InlineData("Flat", " , , ")]
    [InlineData("Flat", "Imran")]
    [InlineData("Flat", "Imran, imran")]
    public async Task Create_rejects_an_unusable_group(string name, string roster)
    {
        await store.Initialize();
        await Assert.ThrowsAsync<ArgumentException>(() => store.Create(name, roster));
    }

    [Fact]
    public async Task Appended_expenses_read_back_unchanged()
    {
        await store.Initialize();
        var id = await store.Create(" Dhanmondi flat ", "Tania, Mitu , Sumi");
        var recorded = new DateTimeOffset(2026, 2, 3, 9, 30, 0, TimeSpan.Zero);
        var rent = new LedgerEvent(1, recorded, new(Guid.NewGuid(), "Rent", 2, 1500000, SplitMode.Exact,
            [new(1, 500000), new(2, 400000), new(3, 600000)]));
        await store.Append(id, rent);

        var book = await store.Read(id);
        Assert.NotNull(book);
        Assert.Equal("Dhanmondi flat", book.House.Name);
        Assert.Equal(new[] { "Tania", "Mitu", "Sumi" }, book.House.People);
        var stored = Assert.Single(book.Ledger.Expenses);
        Assert.Equal(rent.Expense.Parts, stored.Expense.Parts);
        Assert.Equal(rent with { Expense = rent.Expense with { Parts = stored.Expense.Parts } }, stored);
        Assert.Equal(1100000, book.Ledger.Balances[2]);
    }

    [Fact]
    public async Task Invalid_expenses_and_missing_groups_are_not_stored()
    {
        await store.Initialize();
        var bazar = Mirpur.OpeningEvents().First();
        var bad = bazar with { Revision = 2, Expense = bazar.Expense with { Payer = 9 } };
        await Assert.ThrowsAsync<ArgumentException>(() => store.Append(1, bad));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Append(99, Correction(bazar, 2, 500)));
        Assert.Equal(1, (await store.Read(1))!.Ledger.Expenses.First().Revision);
    }

    [Fact]
    public async Task A_stale_revision_is_reported_as_a_conflict()
    {
        await store.Initialize();
        var bazar = Mirpur.OpeningEvents().First();
        await store.Append(1, Correction(bazar, 2, 90000));
        await Assert.ThrowsAsync<EditConflictException>(() => store.Append(1, Correction(bazar, 2, 80000)));
        var book = await store.Read(1);
        Assert.Equal(90000, book!.Ledger.Expenses.First().Expense.Total);
    }

    [Fact]
    public async Task Concurrent_edits_of_one_expense_keep_exactly_one()
    {
        await store.Initialize();
        var bazar = Mirpur.OpeningEvents().First();
        var attempts = Enumerable.Range(1, 8)
            .Select(i => Task.Run(() => store.Append(1, Correction(bazar, 2, 90000 + i))))
            .ToArray();
        var outcome = await Task.WhenAll(attempts.Select(async t =>
        {
            try
            {
                await t;
                return (Saved: true, Message: (string?)null);
            }
            catch (EditConflictException ex)
            {
                return (Saved: false, Message: (string?)ex.Message);
            }
        }));

        Assert.Equal(1, outcome.Count(o => o.Saved));
        Assert.All(outcome.Where(o => !o.Saved), o =>
            Assert.Equal("Someone changed this expense. Reopen it to see the latest version.", o.Message));
        var book = await store.Read(1);
        var edited = book!.Ledger.Expenses.First();
        Assert.Equal(2, edited.Revision);
        Assert.Equal(90000 + Array.FindIndex(outcome, o => o.Saved) + 1, edited.Expense.Total);
    }

    [Fact]
    public async Task Busy_database_logs_sqlite_error_and_preserves_inner_exception()
    {
        await store.Initialize();
        var logger = new CaptureLogger<BookStore>();
        await using var shortServices = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={db.Path};Default Timeout=1"))
            .BuildServiceProvider();
        var busyStore = new BookStore(shortServices.GetRequiredService<IDbContextFactory<HouseBook>>(), logger);

        await using var blocker = new SqliteConnection($"Data Source={db.Path}");
        await blocker.OpenAsync();
        await using var tx = blocker.BeginTransaction(deferred: false);

        var bazar = Mirpur.OpeningEvents().First();
        var ex = await Assert.ThrowsAsync<EditConflictException>(() => busyStore.Append(1, Correction(bazar, 2, 95000)));
        Assert.Equal("The book is busy. Try saving again.", ex.Message);
        var inner = Assert.IsType<SqliteException>(ex.InnerException);
        Assert.Equal(5, inner.SqliteErrorCode);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Same(inner, entry.Exception);
        Assert.Contains("5/", entry.Message);
    }

    [Fact]
    public async Task Null_inputs_and_out_of_range_member_names_are_rejected()
    {
        await store.Initialize();
        await Assert.ThrowsAsync<ArgumentException>(() => store.Create(null!, "Imran, Rafi"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.Create("Flat", null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.Append(1, null!));
        var book = await store.Read(1);
        Assert.NotNull(book);
        Assert.Equal("Imran", book.Name(1));
        Assert.Equal("Hasan", book.Name(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.Name(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.Name(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.Name(5));
    }

    [Fact]
    public async Task Read_returns_null_for_missing_group_and_list_orders_by_name()
    {
        await store.Initialize();
        Assert.Null(await store.Read(999));
        await store.Create("Uttara flat", "Asha, Bina");
        await store.Create("Banani mess", "Rana, Tariq");
        var names = (await store.List()).Select(h => h.Name).ToArray();
        Assert.Equal(new[] { "Banani mess", "Mirpur Mess", "Uttara flat" }, names);
    }

    [Fact]
    public async Task Corrupt_null_portions_json_throws_invalid_data()
    {
        await store.Initialize();
        await using (var context = await db.Factory.CreateDbContextAsync())
        {
            await context.Database.ExecuteSqlRawAsync("UPDATE Bills SET Portions = 'null' WHERE Id = 1");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => store.Read(1));
    }

    [Fact]
    public async Task Concurrent_initialize_seeds_Mirpur_once_without_errors()
    {
        Assert.False(File.Exists(db.Path));
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Run(async () =>
            {
                await start.Task;
                await db.CreateStore().Initialize();
            }))
            .ToArray();
        start.SetResult();
        await Task.WhenAll(tasks);

        var house = Assert.Single(await store.List());
        Assert.Equal("Mirpur Mess", house.Name);
        Assert.Equal(Mirpur.Members, house.People);
        var book = await store.Read(house.Id);
        Assert.NotNull(book);
        Assert.Equal(3, book.Ledger.Expenses.Count());
        Assert.Equal(80000, book.Ledger.Balances[1]);
    }

    [Fact]
    public async Task Append_translates_db_update_wrapping_sqlite_unique_and_busy_errors()
    {
        await store.Initialize();
        var bazar = Mirpur.OpeningEvents().First();

        var uniqueLogger = new CaptureLogger<BookStore>();
        await using var uniqueServices = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={db.Path}")
                .AddInterceptors(new FailBillInsertInterceptor(() => new SqliteException("UNIQUE constraint failed", 19, 2067))))
            .BuildServiceProvider();
        var uniqueStore = new BookStore(uniqueServices.GetRequiredService<IDbContextFactory<HouseBook>>(), uniqueLogger);

        var uniqueEx = await Assert.ThrowsAsync<EditConflictException>(() => uniqueStore.Append(1, Correction(bazar, 2, 91000)));
        Assert.Equal("Someone changed this expense. Reopen it to see the latest version.", uniqueEx.Message);
        Assert.IsType<DbUpdateException>(uniqueEx.InnerException);
        var uniqueLog = Assert.Single(uniqueLogger.Entries);
        Assert.Equal(LogLevel.Warning, uniqueLog.Level);
        Assert.Contains("19/2067", uniqueLog.Message);

        var busyLogger = new CaptureLogger<BookStore>();
        await using var busyServices = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={db.Path}")
                .AddInterceptors(new FailBillInsertInterceptor(() => new SqliteException("database is locked", 5))))
            .BuildServiceProvider();
        var busyStore = new BookStore(busyServices.GetRequiredService<IDbContextFactory<HouseBook>>(), busyLogger);

        var busyEx = await Assert.ThrowsAsync<EditConflictException>(() => busyStore.Append(1, Correction(bazar, 2, 92000)));
        Assert.Equal("The book is busy. Try saving again.", busyEx.Message);
        Assert.IsType<DbUpdateException>(busyEx.InnerException);
        var busyLog = Assert.Single(busyLogger.Entries);
        Assert.Equal(LogLevel.Warning, busyLog.Level);
        Assert.Contains("5/", busyLog.Message);

        var otherLogger = new CaptureLogger<BookStore>();
        await using var otherServices = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={db.Path}")
                .AddInterceptors(new FailBillInsertInterceptor(() => new SqliteException("NOT NULL constraint failed", 19, 1299))))
            .BuildServiceProvider();
        var otherStore = new BookStore(otherServices.GetRequiredService<IDbContextFactory<HouseBook>>(), otherLogger);

        await Assert.ThrowsAsync<DbUpdateException>(() => otherStore.Append(1, Correction(bazar, 2, 93000)));
        Assert.Empty(otherLogger.Entries);
    }

    [Fact]
    public void Mirpur_members_returns_a_fresh_copy_on_each_access()
    {
        var first = Mirpur.Members;
        first[0] = "Mutated";
        Assert.Equal("Imran", Mirpur.Members[0]);
    }

    [Fact]
    public async Task Create_enforces_name_and_roster_limits()
    {
        await store.Initialize();

        var okGroupId = await store.Create(
            new string('g', BookStore.MaxGroupNameLength),
            $"{new string('a', BookStore.MaxMemberNameLength)}, {new string('b', BookStore.MaxMemberNameLength)}");
        Assert.NotNull(await store.Read(okGroupId));

        var maxRoster = string.Join(", ", Enumerable.Range(1, BookStore.MaxMembers).Select(i => $"Member{i}"));
        var okRosterId = await store.Create("Large house", maxRoster);
        Assert.Equal(BookStore.MaxMembers, (await store.Read(okRosterId))!.House.People.Length);

        await Assert.ThrowsAsync<ArgumentException>(() => store.Create(new string('g', BookStore.MaxGroupNameLength + 1), "Asha, Bina"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Create("Flat", $"{new string('a', BookStore.MaxMemberNameLength + 1)}, Bina"));
        var overRoster = string.Join(", ", Enumerable.Range(1, BookStore.MaxMembers + 1).Select(i => $"Member{i}"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Create("Too many", overRoster));
    }

    [Fact]
    public async Task Pre_upgrade_book_with_long_label_and_zero_equal_portion_can_be_opened_and_corrected()
    {
        await store.Initialize();
        var groupId = await store.Create("Legacy flat", "Asha, Bina");
        var legacyId = Guid.NewGuid();
        var longLabel = new string('L', Ledger.MaxLabelLength + 1);
        var recorded = new DateTimeOffset(2025, 1, 10, 12, 0, 0, TimeSpan.Zero);
        var legacyEvent = new LedgerEvent(1, recorded,
            new(legacyId, longLabel, 1, 100, SplitMode.Equal, [new(1, 1), new(2, 0)]));

        await using (var context = await db.Factory.CreateDbContextAsync())
        {
            context.Bills.Add(BillRow.From(groupId, legacyEvent));
            await context.SaveChangesAsync();
        }

        var opened = await store.Read(groupId);
        Assert.NotNull(opened);
        Assert.Equal(longLabel, Assert.Single(opened.Ledger.Expenses).Expense.Label);
        Assert.Equal(50, opened.Ledger.Balances[1]);
        Assert.Equal(-50, opened.Ledger.Balances[2]);

        var stillLong = new LedgerEvent(2, recorded.AddMinutes(1),
            new(legacyId, longLabel, 1, 200, SplitMode.Equal, [new(1, 1), new(2, 1)]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Append(groupId, stillLong));

        var stillZero = new LedgerEvent(2, recorded.AddMinutes(1),
            new(legacyId, "Fixed label", 1, 200, SplitMode.Equal, [new(1, 1), new(2, 0)]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Append(groupId, stillZero));

        var correction = new LedgerEvent(2, recorded.AddMinutes(2),
            new(legacyId, "Fixed label", 1, 200, SplitMode.Equal, [new(1, 1), new(2, 1)]));
        await store.Append(groupId, correction);

        var secondExpense = new LedgerEvent(1, recorded.AddMinutes(3),
            new(Guid.NewGuid(), "Water", 2, 60, SplitMode.Equal, [new(1, 1), new(2, 1)]));
        await store.Append(groupId, secondExpense);

        var updated = await store.Read(groupId);
        Assert.NotNull(updated);
        Assert.Equal(2, updated.Ledger.Expenses.Count());
        var repaired = updated.Ledger.Expenses.First(e => e.Expense.Id == legacyId);
        Assert.Equal(2, repaired.Revision);
        Assert.Equal("Fixed label", repaired.Expense.Label);
        Assert.Equal(70, updated.Ledger.Balances[1]);
        Assert.Equal(-70, updated.Ledger.Balances[2]);
    }

    [Fact]
    public async Task Append_trims_expense_label_before_validating_and_persisting()
    {
        await store.Initialize();
        var groupId = await store.Create("Label test", "Asha, Bina");
        var maxLabel = new string('a', Ledger.MaxLabelLength);
        var paddedAtLimit = new LedgerEvent(1, DateTimeOffset.UnixEpoch,
            new(Guid.NewGuid(), $"  {maxLabel}  ", 1, 100, SplitMode.Equal, [new(1, 1), new(2, 1)]));

        await store.Append(groupId, paddedAtLimit);

        var book = await store.Read(groupId);
        Assert.NotNull(book);
        Assert.Equal(maxLabel, Assert.Single(book.Ledger.Expenses).Expense.Label);

        var paddedOverLimit = new LedgerEvent(1, DateTimeOffset.UnixEpoch,
            new(Guid.NewGuid(), $"  {new string('b', Ledger.MaxLabelLength + 1)}  ", 1, 100, SplitMode.Equal, [new(1, 1), new(2, 1)]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Append(groupId, paddedOverLimit));

        var nullLabel = new LedgerEvent(1, DateTimeOffset.UnixEpoch,
            new(Guid.NewGuid(), null!, 1, 100, SplitMode.Equal, [new(1, 1), new(2, 1)]));
        await Assert.ThrowsAsync<ArgumentException>(() => store.Append(groupId, nullLabel));
    }

    private sealed class FailBillInsertInterceptor(Func<Exception> createException) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"Bills\"", StringComparison.OrdinalIgnoreCase))
                throw createException();
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"Bills\"", StringComparison.OrdinalIgnoreCase))
                throw createException();
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
