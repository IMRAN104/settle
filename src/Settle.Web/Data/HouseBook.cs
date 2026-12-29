using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Settle.Domain;

namespace Settle.Web.Data;

public sealed class House
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public required string[] People { get; set; }

    [NotMapped]
    public IEnumerable<int> MemberIds => Enumerable.Range(1, People.Length);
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

// A group's own category name, saved once and offered again in the picker.
public sealed class CategoryRow
{
    public long Id { get; set; }
    public int HouseId { get; set; }
    public required string Name { get; set; }
}

public sealed class HouseBook(DbContextOptions<HouseBook> options) : DbContext(options)
{
    public DbSet<House> Houses => Set<House>();
    public DbSet<BillRow> Bills => Set<BillRow>();
    public DbSet<CategoryRow> Categories => Set<CategoryRow>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<BillRow>().HasOne<House>().WithMany().HasForeignKey(b => b.HouseId);
        model.Entity<BillRow>().HasIndex(b => new { b.HouseId, b.ExpenseId, b.Revision }).IsUnique();
        model.Entity<CategoryRow>().HasOne<House>().WithMany().HasForeignKey(c => c.HouseId);
        model.Entity<CategoryRow>().HasIndex(c => new { c.HouseId, c.Name }).IsUnique();
    }
}

public sealed record GroupBook(House House, Ledger Ledger)
{
    public IEnumerable<int> Members => House.MemberIds;
    public string Name(int id)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(id, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(id, House.People.Length);
        return House.People[id - 1];
    }
}
