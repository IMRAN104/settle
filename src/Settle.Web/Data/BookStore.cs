using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Settle.Domain;

namespace Settle.Web.Data;

public sealed class EditConflictException : Exception
{
    public EditConflictException(string message) : base(message) { }
    public EditConflictException(string message, Exception innerException) : base(message, innerException) { }
}

public sealed class BookStore(IDbContextFactory<HouseBook> factory, ILogger<BookStore> logger)
{
    public const int MaxGroupNameLength = 200;
    public const int MaxMemberNameLength = 100;
    public const int MaxMembers = 100;
    private const int SqliteBusy = 5;
    private const int SqliteConstraint = 19;
    private const int SqliteConstraintUnique = 2067;
    private const string Stale = "Someone changed this expense. Reopen it to see the latest version.";
    private const string Busy = "The book is busy. Try saving again.";
    private const string MissingGroup = "This group no longer exists.";

    // EnsureCreated leaves a database from before categories untouched, so add the table here.
    // The text matches EF's generated DDL, so new and upgraded books have the same schema.
    private const string CategoriesSchema = """
        CREATE TABLE IF NOT EXISTS "Categories" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_Categories" PRIMARY KEY AUTOINCREMENT,
            "HouseId" INTEGER NOT NULL,
            "Name" TEXT NOT NULL,
            CONSTRAINT "FK_Categories_Houses_HouseId" FOREIGN KEY ("HouseId") REFERENCES "Houses" ("Id") ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_Categories_HouseId_Name" ON "Categories" ("HouseId", "Name");
        """;

    public async Task Initialize()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        await using var transaction = connection.BeginTransaction(deferred: false);
        await db.Database.UseTransactionAsync(transaction);
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync(CategoriesSchema);
        if (!await db.Houses.AnyAsync())
        {
            var house = Mirpur.House();
            db.Add(house);
            await db.SaveChangesAsync();
            db.AddRange(Mirpur.OpeningEvents().Select(e => BillRow.From(house.Id, e)));
            await db.SaveChangesAsync();
        }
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
        var trimmedName = name?.Trim() ?? "";
        var members = roster.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (trimmedName.Length == 0 || members.Length < 2 ||
            members.Distinct(StringComparer.OrdinalIgnoreCase).Count() != members.Length)
            throw new ArgumentException("Give the group a name and enter at least two different member names.");
        if (trimmedName.Length > MaxGroupNameLength)
            throw new ArgumentException($"Keep the group name within {MaxGroupNameLength} characters.");
        if (members.Length > MaxMembers)
            throw new ArgumentException($"A group can have at most {MaxMembers} members.");
        if (members.Any(m => m.Length > MaxMemberNameLength))
            throw new ArgumentException($"Keep each member name within {MaxMemberNameLength} characters.");
        await using var db = await factory.CreateDbContextAsync();
        var house = new House { Name = trimmedName, People = members };
        db.Add(house);
        await db.SaveChangesAsync();
        return house.Id;
    }

    public async Task<GroupBook?> Read(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        var house = await db.Houses.AsNoTracking().SingleOrDefaultAsync(h => h.Id == id);
        return house is null ? null : new(house, Ledger.Replay(house.MemberIds, await History(db, id)));
    }

    public async Task Append(int id, LedgerEvent next)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(next.Expense);
        var normalized = next with { Expense = next.Expense with { Label = next.Expense.Label?.Trim() ?? "" } };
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
                ?? throw new ArgumentException(MissingGroup);
            var history = await History(db, id);
            if (history.Count(e => e.Expense.Id == normalized.Expense.Id) != normalized.Revision - 1)
                throw new EditConflictException(Stale);
            _ = Ledger.Replay(house.MemberIds, history, normalized);
            db.Add(BillRow.From(id, normalized));
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException
        {
            SqliteErrorCode: SqliteConstraint,
            SqliteExtendedErrorCode: SqliteConstraintUnique
        } sqlite)
        {
            throw Conflict(ex, sqlite, id, next, "Revision conflict", Stale);
        }
        catch (Exception ex) when (AsBusy(ex) is { } sqlite)
        {
            throw Conflict(ex, sqlite, id, next, "Database busy", Busy);
        }
    }

    // Custom names cannot be removed yet and the app has no sign-in, so a group's list is capped
    // to keep typos and junk from piling up in the picker and the database.
    public const int MaxCustomCategories = 50;

    public static string TooManyCategories { get; } =
        $"A group can keep up to {MaxCustomCategories} categories of its own.";

    // A group's saved category names, oldest first.
    public async Task<List<string>> Categories(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Categories.AsNoTracking().Where(c => c.HouseId == id).OrderBy(c => c.Id)
            .Select(c => c.Name).ToListAsync();
    }

    // Saves a custom category for the group and returns the stored name. A name the group
    // already has, in any letter case, is returned instead of saving a near duplicate.
    public async Task<string> AddCategory(int id, string name)
    {
        var normalized = CategoryCatalog.Normalize(name);
        // A name of only joiners (U+200C, U+200D) would show as a blank row and match empty searches.
        if (CategoryCatalog.SearchKey(normalized).Length == 0)
            throw new ArgumentException("Give the new category a name.");
        if (normalized.Length > Ledger.MaxLabelLength)
            throw new ArgumentException($"Keep the category name within {Ledger.MaxLabelLength} characters.");
        if (normalized.StartsWith(CategoryCatalog.Prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"A category name cannot start with \"{CategoryCatalog.Prefix}\".");
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        try
        {
            var connection = (SqliteConnection)db.Database.GetDbConnection();
            await using var transaction = connection.BeginTransaction(deferred: false);
            await db.Database.UseTransactionAsync(transaction);
            if (!await db.Houses.AnyAsync(h => h.Id == id))
                throw new ArgumentException(MissingGroup);
            var names = await db.Categories.Where(c => c.HouseId == id).OrderBy(c => c.Id).Select(c => c.Name).ToListAsync();
            if (names.Find(n => CategoryCatalog.SameName(n, normalized)) is { } existing)
                return existing;
            if (names.Count >= MaxCustomCategories)
                throw new ArgumentException(TooManyCategories);
            db.Add(new CategoryRow { HouseId = id, Name = normalized });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            return normalized;
        }
        catch (Exception ex) when (AsBusy(ex) is { } sqlite)
        {
            logger.LogWarning(ex, "Database busy adding a category to group {GroupId} (SQLite {ErrorCode}).",
                id, sqlite.SqliteErrorCode);
            throw new EditConflictException(Busy, ex);
        }
    }

    private EditConflictException Conflict(Exception ex, SqliteException sqlite, int groupId, LedgerEvent next,
        string reason, string message)
    {
        logger.LogWarning(ex,
            "{Reason} saving group {GroupId} expense {ExpenseId} revision {Revision} (SQLite {ErrorCode}/{ExtendedErrorCode}).",
            reason, groupId, next.Expense.Id, next.Revision, sqlite.SqliteErrorCode, sqlite.SqliteExtendedErrorCode);
        return new EditConflictException(message, ex);
    }

    private static SqliteException? AsBusy(Exception ex) => ex switch
    {
        SqliteException { SqliteErrorCode: SqliteBusy } sqlite => sqlite,
        DbUpdateException { InnerException: SqliteException { SqliteErrorCode: SqliteBusy } sqlite } => sqlite,
        _ => null
    };

    private static async Task<LedgerEvent[]> History(HouseBook db, int id)
    {
        var rows = await db.Bills.AsNoTracking().Where(b => b.HouseId == id).OrderBy(b => b.Id).ToListAsync();
        return rows.Select(b => b.Read()).ToArray();
    }
}
