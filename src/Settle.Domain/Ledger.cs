namespace Settle.Domain;

public sealed record Expense(Guid Id, string Label, int Payer, long Total, SplitMode Mode, Portion[] Parts);
public sealed record LedgerEvent(int Revision, DateTimeOffset RecordedAt, Expense Expense);
public sealed record Entry(int Revision, DateTimeOffset RecordedAt, string Label, int Member, long Change);

public sealed class Ledger
{
    public const int MaxLabelLength = 200;
    private readonly Dictionary<Guid, LedgerEvent> current = new();
    private readonly Dictionary<Guid, IReadOnlyList<Allocation>> allocations = new();
    private readonly List<Guid> order = new();
    private readonly Dictionary<int, long> balances = new();
    private readonly List<Entry> entries = new();

    public IReadOnlyDictionary<int, long> Balances { get; }
    public IEnumerable<LedgerEvent> Expenses => order.Select(id => current[id]);
    public IEnumerable<Entry> Explain(int member) => entries.Where(e => e.Member == member);
    public IReadOnlyList<Allocation> Allocations(Guid expenseId) => allocations[expenseId];

    public Ledger(IEnumerable<int> members, IEnumerable<LedgerEvent> events)
        : this(members, events, strictHistory: true, incoming: null) { }

    public static Ledger Replay(IEnumerable<int> members, IEnumerable<LedgerEvent> history,
        LedgerEvent? incoming = null) =>
        new(members, history, strictHistory: false, incoming);

    private Ledger(IEnumerable<int> members, IEnumerable<LedgerEvent> events, bool strictHistory,
        LedgerEvent? incoming)
    {
        ArgumentNullException.ThrowIfNull(members);
        ArgumentNullException.ThrowIfNull(events);
        foreach (var member in members)
        {
            if (!balances.TryAdd(member, 0))
                throw new ArgumentException("Each group member needs a different id.");
        }
        foreach (var item in events)
            Apply(item, strictHistory);
        if (incoming is not null)
            Apply(incoming, strict: true);
        Balances = balances.AsReadOnly();
    }

    private Allocation[] Split(Expense expense, bool strict)
    {
        ArgumentNullException.ThrowIfNull(expense.Parts);
        if (string.IsNullOrWhiteSpace(expense.Label) || !balances.ContainsKey(expense.Payer) ||
            expense.Parts.Any(p => !balances.ContainsKey(p.Member)))
            throw new ArgumentException("Choose group members and give the expense a name.");
        if (strict && expense.Label.Length > MaxLabelLength)
            throw new ArgumentException($"Keep the expense name within {MaxLabelLength} characters.");
        return Allocator.Split(expense.Id, expense.Total, expense.Mode, expense.Parts, allowZeroEqual: !strict);
    }

    private static Dictionary<int, long> Net(Expense expense, IEnumerable<Allocation> split)
    {
        var net = split.ToDictionary(a => a.Member, a => -a.Minor);
        net[expense.Payer] = net.GetValueOrDefault(expense.Payer) + expense.Total;
        return net;
    }

    private void Apply(LedgerEvent item, bool strict)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(item.Expense);
        var expense = item.Expense;
        current.TryGetValue(expense.Id, out var previous);
        if (item.Revision != (previous?.Revision ?? 0) + 1)
            throw new ArgumentException("This expense has a missing or repeated revision.");

        var split = Split(expense, strict);
        var before = previous is null ? new Dictionary<int, long>() : Net(previous.Expense, allocations[expense.Id]);
        var after = Net(expense, split);
        foreach (var member in before.Keys.Union(after.Keys))
        {
            var delta = after.GetValueOrDefault(member) - before.GetValueOrDefault(member);
            if (delta == 0)
                continue;
            balances[member] = checked(balances[member] + delta);
            entries.Add(new(item.Revision, item.RecordedAt, expense.Label, member, delta));
        }
        if (previous is null)
            order.Add(expense.Id);
        current[expense.Id] = item;
        allocations[expense.Id] = Array.AsReadOnly(split);
    }
}
