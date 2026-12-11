namespace Settle.Domain;

public sealed record Expense(Guid Id, string Label, int Payer, long Total, SplitMode Mode, Portion[] Parts);
public sealed record LedgerEvent(int Revision, DateTimeOffset RecordedAt, Expense Expense);
public sealed record Entry(Guid ExpenseId, int Revision, DateTimeOffset RecordedAt, string Label, int Member, long Change);

public sealed class Ledger
{
    private readonly Dictionary<Guid, LedgerEvent> current = new();
    private readonly Dictionary<int, long> balances;
    private readonly List<Entry> entries = new();

    public IReadOnlyDictionary<int, long> Balances => balances;
    public IEnumerable<LedgerEvent> Expenses => current.Values;
    public IEnumerable<Entry> Explain(int member) => entries.Where(e => e.Member == member);

    public Ledger(IEnumerable<int> members, IEnumerable<LedgerEvent> events)
    {
        balances = members.ToDictionary(id => id, _ => 0L);
        foreach (var item in events) Apply(item);
    }

    private Dictionary<int, long> Net(Expense expense)
    {
        if (string.IsNullOrWhiteSpace(expense.Label) || !balances.ContainsKey(expense.Payer) ||
            expense.Parts.Any(p => !balances.ContainsKey(p.Member)))
            throw new ArgumentException("Choose group members and give the expense a name.");
        var net = Allocator.Split(expense.Id, expense.Total, expense.Mode, expense.Parts)
            .ToDictionary(a => a.Member, a => -a.Minor);
        net[expense.Payer] = net.GetValueOrDefault(expense.Payer) + expense.Total;
        return net;
    }

    private void Apply(LedgerEvent item)
    {
        var expense = item.Expense;
        current.TryGetValue(expense.Id, out var previous);
        if (item.Revision != (previous?.Revision ?? 0) + 1)
            throw new ArgumentException("This expense has a missing or repeated revision.");

        var before = previous is null ? new Dictionary<int, long>() : Net(previous.Expense);
        var after = Net(expense);
        foreach (var member in before.Keys.Union(after.Keys))
        {
            var delta = checked(after.GetValueOrDefault(member) - before.GetValueOrDefault(member));
            balances[member] = checked(balances[member] + delta);
            entries.Add(new(expense.Id, item.Revision, item.RecordedAt, expense.Label, member, delta));
        }
        current[expense.Id] = item;
    }
}
