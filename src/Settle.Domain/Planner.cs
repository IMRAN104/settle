namespace Settle.Domain;

public sealed record Transfer(int From, int To, long Minor);

public static class Planner
{
    public const int ExactLimit = 8;

    public static Transfer[] Plan(IReadOnlyDictionary<int, long> balances, bool useExact = true)
    {
        ArgumentNullException.ThrowIfNull(balances);
        if (balances.Values.Aggregate((Int128)0, (s, n) => s + n) != 0)
            throw new ArgumentException("Balances must add up to zero.");
        var ids = balances.Where(p => p.Value != 0).Select(p => p.Key).Order().ToArray();
        var amounts = ids.Select(id => (Int128)balances[id]).ToArray();
        var result = new List<Transfer>();
        var greedy = amounts.ToArray();
        while (greedy.Any(n => n < 0))
        {
            var from = Array.IndexOf(greedy, greedy.Min());
            var to = Array.IndexOf(greedy, greedy.Max());
            var paid = (long)Int128.Min(-greedy[from], greedy[to]);
            result.Add(new(ids[from], ids[to], paid));
            greedy[from] += paid;
            greedy[to] -= paid;
        }

        // Minimum settlement is NP-hard, but eight open accounts are cheap to search.
        // Every account has to reach zero with some partner, so trying each partner
        // for the first open account covers every optimal plan.
        if (useExact && ids.Length <= ExactLimit)
            Search(new List<Transfer>());
        return result.ToArray();

        void Search(List<Transfer> path)
        {
            var first = Array.FindIndex(amounts, n => n != 0);
            if (first < 0)
            {
                result = new(path);
                return;
            }
            var debtors = amounts.Count(n => n < 0);
            var creditors = amounts.Count(n => n > 0);
            if (path.Count + Math.Max(debtors, creditors) >= result.Count)
                return;
            for (var other = first + 1; other < amounts.Length; other++)
            {
                if (amounts[other] == 0 || amounts[other] > 0 == amounts[first] > 0)
                    continue;
                var (from, to) = amounts[first] < 0 ? (first, other) : (other, first);
                var paid = (long)Int128.Min(-amounts[from], amounts[to]);
                amounts[from] += paid;
                amounts[to] -= paid;
                path.Add(new(ids[from], ids[to], paid));
                Search(path);
                path.RemoveAt(path.Count - 1);
                amounts[to] += paid;
                amounts[from] -= paid;
            }
        }
    }
}
