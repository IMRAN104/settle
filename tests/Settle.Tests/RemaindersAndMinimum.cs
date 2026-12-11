using Settle.Domain;
using Xunit;

namespace Settle.Tests;

public class RemaindersAndMinimum
{
    [Fact]
    public void The_largest_fraction_gets_the_spare_poisha()
    {
        var parts = new Portion[] { new(1, 20), new(2, 30), new(3, 50) };
        var split = Allocator.Split(Guid.Empty, 7, SplitMode.Shares, parts);
        Assert.Equal(new long[] { 1, 2, 4 }, split.Select(p => p.Minor));
        var percent = parts.Select(p => p with { Value = p.Value * 100 }).ToArray();
        Assert.Equal(split, Allocator.Split(Guid.Empty, 7, SplitMode.Percent, percent));
    }

    [Fact]
    public void Equal_remainders_do_not_always_favour_the_same_person()
    {
        var winners = Enumerable.Range(1, 40).Select(i =>
            Allocator.Split(new Guid(i, 0, 0, new byte[8]), 1, SplitMode.Equal, [new(1, 1), new(2, 1)])
                .Single(p => p.Minor == 1).Member);
        Assert.Equal(2, winners.Distinct().Count());
    }

    [Fact]
    public void Small_plans_match_an_independent_zero_sum_partition_count()
    {
        var random = new Random(7904);
        for (var trial = 0; trial < 200; trial++)
        {
            var balances = new long[random.Next(2, 9)];
            for (int i = 0; i < balances.Length - 1; i++) balances[i] = random.Next(-9, 10);
            balances[^1] = -balances.Sum();
            var groups = new int[1 << balances.Length];
            for (var mask = 1; mask < groups.Length; mask++)
            {
                long sum = 0;
                for (var i = 0; i < balances.Length; i++)
                {
                    int bit = 1 << i;
                    if ((mask & bit) == 0) continue;
                    sum += balances[i];
                    groups[mask] = Math.Max(groups[mask], groups[mask ^ bit]);
                }
                // A zero-sum subset can close another independent settlement group.
                if (sum == 0) groups[mask]++;
            }
            var accounts = balances.Select((n, i) => (i, n)).ToDictionary(p => p.i, p => p.n);
            Assert.Equal(balances.Length - groups[^1], Planner.Plan(accounts).Length);
        }
    }
}
