namespace Settle.Domain;

public sealed record Transfer(int From, int To, long Minor);

public static class Planner
{
    public static Transfer[] Plan(IReadOnlyDictionary<int, long> balances, bool useExact = true)
    {
        if (balances.Values.Aggregate((Int128)0, (s, n) => s + n) != 0)
            throw new ArgumentException("Balances must add up to zero.");
        var ids = balances.Keys.Order().ToArray();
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

        // Minimum settlement is NP-hard. At eight people we can afford to try
        // each possible leaf of an optimal (cycle-free) transfer graph.
        if (useExact && ids.Length <= 8)
            Search(new List<Transfer>());
        return result.ToArray();

        void Search(List<Transfer> path)
        {
            int debtors = amounts.Count(n => n < 0), creditors = amounts.Count(n => n > 0);
            if (debtors == 0)
            {
                result = new(path);
                return;
            }
            if (path.Count + Math.Max(debtors, creditors) >= result.Count) return;
            for (var i = 0; i < amounts.Length; i++)
            for (var j = 0; j < amounts.Length; j++)
            {
                if (amounts[i] >= 0 || amounts[j] <= 0) continue;
                var paid = (long)Int128.Min(-amounts[i], amounts[j]);
                amounts[i] += paid;
                amounts[j] -= paid;
                path.Add(new(ids[i], ids[j], paid));
                Search(path);
                path.RemoveAt(path.Count - 1);
                amounts[j] += paid;
                amounts[i] -= paid;
            }
        }
    }
}
