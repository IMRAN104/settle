using Microsoft.EntityFrameworkCore;
using Settle.Domain;
using System.Text.Json;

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
        JsonSerializer.Deserialize<Portion[]>(Portions)!));

    public static BillRow From(int house, LedgerEvent e) => new()
    {
        HouseId = house, ExpenseId = e.Expense.Id, Revision = e.Revision, RecordedAt = e.RecordedAt,
        Label = e.Expense.Label, Payer = e.Expense.Payer, Minor = e.Expense.Total,
        Mode = e.Expense.Mode, Portions = JsonSerializer.Serialize(e.Expense.Parts)
    };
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
    public string Name(int id) => House.People[id - 1];
}

public sealed class BookStore(IDbContextFactory<HouseBook> factory)
{
    public async Task Initialize()
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Houses.AnyAsync()) return;
        var house = new House { Name = "Mirpur Mess", People = Mirpur.Members };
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
        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var house = await db.Houses.SingleAsync(h => h.Id == id);
        var history = await History(db, id);
        if (history.Count(e => e.Expense.Id == next.Expense.Id) != next.Revision - 1)
            throw new ArgumentException("Someone changed this expense. Reopen it to see the latest version.");
        _ = new Ledger(Enumerable.Range(1, house.People.Length), history.Append(next));
        db.Add(BillRow.From(id, next));
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    private static async Task<LedgerEvent[]> History(HouseBook db, int id)
    {
        var rows = await db.Bills.AsNoTracking().Where(b => b.HouseId == id).OrderBy(b => b.Id).ToListAsync();
        return rows.Select(b => b.Read()).ToArray();
    }
}
