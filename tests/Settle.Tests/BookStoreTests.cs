using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Settle.Domain;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public sealed class BookStoreTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"settle-{Guid.NewGuid():N}.db");
    private readonly ServiceProvider services;
    private readonly BookStore store;

    public BookStoreTests()
    {
        services = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={path}"))
            .BuildServiceProvider();
        store = new BookStore(services.GetRequiredService<IDbContextFactory<HouseBook>>(), NullLogger<BookStore>.Instance);
    }

    public void Dispose()
    {
        services.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            File.Delete(file);
    }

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
                return true;
            }
            catch (EditConflictException)
            {
                return false;
            }
        }));

        Assert.Equal(1, outcome.Count(saved => saved));
        var book = await store.Read(1);
        var edited = book!.Ledger.Expenses.First();
        Assert.Equal(2, edited.Revision);
        Assert.Equal(90000 + Array.IndexOf(outcome, true) + 1, edited.Expense.Total);
    }

    [Fact]
    public async Task Busy_database_logs_sqlite_error_and_preserves_inner_exception()
    {
        await store.Initialize();
        var logger = new CaptureLogger<BookStore>();
        await using var shortServices = new ServiceCollection()
            .AddDbContextFactory<HouseBook>(o => o.UseSqlite($"Data Source={path};Default Timeout=1"))
            .BuildServiceProvider();
        var busyStore = new BookStore(shortServices.GetRequiredService<IDbContextFactory<HouseBook>>(), logger);

        await using var blocker = new SqliteConnection($"Data Source={path}");
        await blocker.OpenAsync();
        await using var tx = blocker.BeginTransaction(deferred: false);

        var bazar = Mirpur.OpeningEvents().First();
        var ex = await Assert.ThrowsAsync<EditConflictException>(() => busyStore.Append(1, Correction(bazar, 2, 95000)));
        var inner = Assert.IsType<SqliteException>(ex.InnerException);
        Assert.Equal(5, inner.SqliteErrorCode);
        var entry = Assert.Single(logger.Messages);
        Assert.Contains("5/", entry);
    }

    [Fact]
    public async Task Null_inputs_and_out_of_range_member_names_are_rejected()
    {
        await store.Initialize();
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

    private sealed class CaptureLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
