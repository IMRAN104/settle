using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Settle.Domain;

namespace Settle.Web.Data;

public sealed class House
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string[] People { get; set; }
}

public sealed class BillRow
{
    public long Id { get; set; }
    public int HouseId { get; set; }
    public Guid ExpenseId { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public required string Label { get; set; }
    public int Payer { get; set; }
    public long Minor { get; set; }
    public SplitMode Mode { get; set; }
    public required string Portions { get; set; }

    public LedgerEvent Read() => new(Revision, RecordedAt, new(ExpenseId, Label, Payer, Minor, Mode,
        JsonSerializer.Deserialize<Portion[]>(Portions) ?? throw new InvalidDataException($"Bill {Id} has no portions.")));

    public static BillRow From(int house, LedgerEvent e) => new()
    {
        HouseId = house, ExpenseId = e.Expense.Id, Revision = e.Revision, RecordedAt = e.RecordedAt,
        Label = e.Expense.Label, Payer = e.Expense.Payer, Minor = e.Expense.Total,
        Mode = e.Expense.Mode, Portions = JsonSerializer.Serialize(e.Expense.Parts)
    };
}

public sealed class EditConflictException : Exception
{
    public EditConflictException(string message) : base(message) { }
    public EditConflictException(string message, Exception innerException) : base(message, innerException) { }
}

public sealed class HouseBook(DbContextOptions<HouseBook> options) : DbContext(options)
{
    public DbSet<House> Houses => Set<House>();
    public DbSet<BillRow> Bills => Set<BillRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<BillRow>().HasOne<House>().WithMany().HasForeignKey(b => b.HouseId);
        model.Entity<BillRow>().HasIndex(b => new { b.HouseId, b.ExpenseId, b.Revision }).IsUnique();
    }
}

public sealed record GroupBook(House House, Ledger Ledger)
{
    public IEnumerable<int> Members => Enumerable.Range(1, House.People.Length);
    public string Name(int id)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(id, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(id, House.People.Length);
        return House.People[id - 1];
    }
}

public sealed class BookStore(IDbContextFactory<HouseBook> factory, ILogger<BookStore> logger)
{
    public async Task Initialize()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Houses.AnyAsync()) return;
        var house = new House { Name = "Mirpur Mess", People = [.. Mirpur.Members] };
        db.Add(house);
        await db.SaveChangesAsync();
        db.AddRange(Mirpur.OpeningEvents().Select(e => BillRow.From(house.Id, e)));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task<List<House>> List()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Houses.AsNoTracking().OrderBy(h => h.Name).ToListAsync();
    }

    public async Task<int> Create(string name, string roster)
    {
        ArgumentNullException.ThrowIfNull(roster);
        var members = roster.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (string.IsNullOrWhiteSpace(name) || members.Length < 2 ||
            members.Distinct(StringComparer.OrdinalIgnoreCase).Count() != members.Length)
            throw new ArgumentException("Give the group a name and enter at least two different member names.");
        await using var db = await factory.CreateDbContextAsync();
        var house = new House { Name = name.Trim(), People = members };
        db.Add(house);
        await db.SaveChangesAsync();
        return house.Id;
    }

    public async Task<GroupBook?> Read(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        var house = await db.Houses.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id);
        return house is null ? null : new(house, new(Enumerable.Range(1, house.People.Length), await History(db, id)));
    }

    public async Task Append(int id, LedgerEvent next)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(next.Expense);
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        try
        {
            // Take the write lock before reading, so a second editor waits for the first
            // to commit and then sees its revision instead of failing on the lock upgrade.
            var connection = (SqliteConnection)db.Database.GetDbConnection();
            await using var transaction = connection.BeginTransaction(deferred: false);
            await db.Database.UseTransactionAsync(transaction);
            var house = await db.Houses.SingleOrDefaultAsync(h => h.Id == id)
                ?? throw new ArgumentException("This group no longer exists.");
            var history = await History(db, id);
            if (history.Count(e => e.Expense.Id == next.Expense.Id) != next.Revision - 1)
                throw new EditConflictException(Stale);
            _ = new Ledger(Enumerable.Range(1, house.People.Length), history.Append(next));
            db.Add(BillRow.From(id, next));
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: 19, SqliteExtendedErrorCode: 2067 } sqlite)
        {
            logger.LogWarning(ex,
                "Revision conflict saving group {GroupId} expense {ExpenseId} revision {Revision} (SQLite {ErrorCode}/{ExtendedErrorCode}).",
                id, next.Expense.Id, next.Revision, sqlite.SqliteErrorCode, sqlite.SqliteExtendedErrorCode);
            throw new EditConflictException(Stale, ex);
        }
        catch (Exception ex) when (AsBusy(ex) is { } sqlite)
        {
            logger.LogWarning(ex,
                "Database busy saving group {GroupId} expense {ExpenseId} revision {Revision} (SQLite {ErrorCode}/{ExtendedErrorCode}).",
                id, next.Expense.Id, next.Revision, sqlite.SqliteErrorCode, sqlite.SqliteExtendedErrorCode);
            throw new EditConflictException("The book is busy. Try saving again.", ex);
        }
    }

    private const string Stale = "Someone changed this expense. Reopen it to see the latest version.";

    private static SqliteException? AsBusy(Exception ex) => ex switch
    {
        SqliteException { SqliteErrorCode: 5 } sqlite => sqlite,
        DbUpdateException { InnerException: SqliteException { SqliteErrorCode: 5 } sqlite } => sqlite,
        _ => null
    };

    private static async Task<LedgerEvent[]> History(HouseBook db, int id)
    {
        var rows = await db.Bills.AsNoTracking().Where(b => b.HouseId == id).OrderBy(b => b.Id).ToListAsync();
        return rows.Select(b => b.Read()).ToArray();
    }
}
