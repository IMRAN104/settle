using Settle.Domain;
using Settle.Web.Data;
using Xunit;

namespace Settle.Tests;

public class Accounts
{
    // Splits limit into count positive pieces at random cut points.
    private static long[] Pieces(Random random, long limit, int count)
    {
        var cuts = new SortedSet<long> { 0, limit };
        while (cuts.Count <= Math.Min(count, limit))
            cuts.Add(random.NextInt64(1, limit));
        return cuts.Zip(cuts.Skip(1), (a, b) => b - a).ToArray();
    }

    [Theory]
    [InlineData(SplitMode.Equal)]
    [InlineData(SplitMode.Shares)]
    [InlineData(SplitMode.Percent)]
    [InlineData(SplitMode.Exact)]
    public void Every_poisha_has_a_home(SplitMode mode)
    {
        var random = new Random(574);
        for (var run = 0; run < 400; run++)
        {
            var total = random.NextInt64(1, Allocator.MaxTotal + 1);
            var limit = mode switch { SplitMode.Exact => total, SplitMode.Percent => Allocator.PercentTotal, _ => long.MaxValue };
            var parts = Pieces(random, limit, random.Next(1, 12))
                .Select((weight, i) => new Portion(i, weight)).ToArray();
            var id = new Guid(run, 0, 0, new byte[8]);
            var result = Allocator.Split(id, total, mode, parts);
            Assert.Equal(total, result.Sum(p => p.Minor));
            Assert.All(result, p => Assert.True(p.Minor >= 0));
            var shuffled = parts.ToArray();
            random.Shuffle(shuffled);
            Assert.Equal(result, Allocator.Split(id, total, mode, shuffled));
            if (mode == SplitMode.Exact)
                Assert.Equal(parts.Select(p => p.Value), result.Select(p => p.Minor));
        }
    }

    [Fact]
    public void Invalid_totals_and_repeated_members_are_rejected()
    {
        foreach (var mode in new[] { SplitMode.Exact, SplitMode.Percent })
            Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 200, mode, [new(1, 100)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 1, SplitMode.Equal, [new(1, 1), new(1, 1)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Equal, [new(1, 1), new(2, 0)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Equal, [new(1, -1)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Shares, [new(1, 1), new(2, 0)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Exact, [new(1, 100), new(2, 0)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Percent, [new(1, Allocator.PercentTotal), new(2, 0)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 0, SplitMode.Equal, [new(1, 1)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, -50, SplitMode.Equal, [new(1, 1)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Equal, []));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, Allocator.MaxTotal + 1, SplitMode.Equal, [new(1, 1)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, (SplitMode)99, [new(1, 1)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Shares, [new(1, -1)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Exact, [new(1, -100)]));
        Assert.Throws<ArgumentException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Percent, [new(1, -100)]));
        Assert.Throws<ArgumentNullException>(() => Allocator.Split(Guid.Empty, 100, SplitMode.Equal, null!));
        Assert.Throws<ArgumentNullException>(() => new Ledger(null!, []));
        Assert.Throws<ArgumentNullException>(() => new Ledger([1, 2], null!));
        Assert.Throws<ArgumentNullException>(() => Planner.Plan(null!));
        Assert.Throws<ArgumentException>(() => Money.Parse("0.001"));
        Assert.Throws<ArgumentException>(() => Money.Parse("0.00"));
        Assert.Throws<ArgumentNullException>(() => Money.Parse(null!));
        Assert.Equal(long.MaxValue, Money.Parse(Money.Format(long.MaxValue)));
        Assert.Equal("-0.01", Money.Format(-1));
        Assert.Equal("0.00", Money.Format(0));
    }

    private static Expense RandomExpense(Random random, Guid id, int[] members)
    {
        var mode = (SplitMode)random.Next(4);
        var total = random.NextInt64(1000, 900000);
        var sharing = members.ToArray();
        random.Shuffle(sharing);
        sharing = sharing[..random.Next(1, sharing.Length + 1)];
        var weights = mode switch
        {
            SplitMode.Equal => sharing.Select(_ => 1L).ToArray(),
            SplitMode.Shares => sharing.Select(_ => random.NextInt64(1, 10)).ToArray(),
            SplitMode.Percent => Pieces(random, Allocator.PercentTotal, sharing.Length),
            _ => Pieces(random, total, sharing.Length)
        };
        var parts = sharing.Zip(weights, (m, w) => new Portion(m, w)).ToArray();
        return new(id, "Bill", members[random.Next(members.Length)], total, mode, parts);
    }

    [Fact]
    public void Random_ledgers_and_plans_clear_to_zero()
    {
        var random = new Random(942);
        var modes = new HashSet<SplitMode>();
        for (var run = 0; run < 200; run++)
        {
            var members = Enumerable.Range(1, random.Next(2, 12)).ToArray();
            var events = members.Select(m => new LedgerEvent(1, DateTimeOffset.UnixEpoch,
                RandomExpense(random, new Guid(m, 0, 0, new byte[8]), members))).ToList();
            var latest = events.ToDictionary(e => e.Expense.Id, e => e.Revision);
            for (var edit = random.Next(1, 6); edit > 0; edit--)
            {
                var id = events[random.Next(members.Length)].Expense.Id;
                events.Add(new(++latest[id], DateTimeOffset.UnixEpoch, RandomExpense(random, id, members)));
            }
            modes.UnionWith(events.Select(e => e.Expense.Mode));

            var ledger = new Ledger(members, events);
            Assert.Equal(0L, ledger.Balances.Values.Sum());
            foreach (var member in members)
                Assert.Equal(ledger.Balances[member], ledger.Explain(member).Sum(e => e.Change));
            var fresh = new Ledger(members, ledger.Expenses.Select(e => e with { Revision = 1 }));
            Assert.Equal(fresh.Balances, ledger.Balances);

            var plan = Planner.Plan(ledger.Balances);
            var open = ledger.Balances.Values.Count(b => b != 0);
            Assert.True(plan.Length <= Math.Max(0, open - 1));
            var remaining = ledger.Balances.ToDictionary();
            foreach (var t in plan)
            {
                Assert.True(t.Minor > 0);
                remaining[t.From] += t.Minor;
                remaining[t.To] -= t.Minor;
            }
            Assert.All(remaining.Values, value => Assert.Equal(0L, value));
        }
        Assert.Equal(4, modes.Count);
    }

    [Fact]
    public void Search_can_beat_the_largest_pair_first()
    {
        long[] amounts = [-8, -7, -5, 12, 8];
        var balances = amounts.Select((n, i) => (i, n)).ToDictionary(p => p.i, p => p.n);
        // Greedy first pays 8 toward 12 and takes 4 transfers; exact search finds 3.
        Assert.True(Planner.IsExact(balances));
        Assert.Equal(3, Planner.Plan(balances).Length);
        foreach (var settled in Enumerable.Range(10, 4))
            balances[settled] = 0;
        Assert.True(Planner.IsExact(balances));
        Assert.Equal(3, Planner.Plan(balances).Length);
    }

    [Fact]
    public void Correction_replaces_the_effect_and_keeps_the_first_entry()
    {
        var initial = Mirpur.OpeningEvents().First();
        var edit = initial with
        {
            Revision = 2,
            Expense = initial.Expense with
            {
                Payer = 2,
                Parts = [new(1, 1)],
                Total = 1250
            }
        };
        var ledger = new Ledger([1, 2, 3, 4], [initial, edit]);
        Assert.Equal(new long[] { 100000, -101250 }, ledger.Explain(1).Select(e => e.Change));
        Assert.Equal(new long[] { -1250, 1250, 0, 0 }, new[] { 1, 2, 3, 4 }.Select(m => ledger.Balances[m]));
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2, 3, 4], [initial, edit, edit]));
    }

    [Fact]
    public void Mirpur_bazar_gives_the_last_poisha_to_Rafi()
    {
        var bill = Mirpur.OpeningEvents().First().Expense;
        var splits = Allocator.Split(bill.Id, bill.Total, bill.Mode, bill.Parts);
        Assert.Equal(new Allocation[] { new(2, 33334), new(3, 33333), new(4, 33333) }, splits);
    }

    [Fact]
    public void Nine_household_ious_clear_in_three_transfers()
    {
        var ledger = new Ledger([1, 2, 3, 4], Mirpur.OpeningEvents());
        Assert.Equal(9, ledger.Expenses.Sum(e => e.Expense.Parts.Count(p => p.Member != e.Expense.Payer)));
        Assert.Equal(new long[] { 80000, 6666, -33333, -53333 }, new[] { 1, 2, 3, 4 }.Select(m => ledger.Balances[m]));
        Assert.Equal(new long[] { -33334, 45000, -5000 }, ledger.Explain(2).Select(e => e.Change));
        // Imran 1, Rafi 2, Nabil 3, Hasan 4, as in the README walkthrough.
        Assert.Equal(new Transfer[] { new(4, 1, 53333), new(3, 1, 26667), new(3, 2, 6666) }, Planner.Plan(ledger.Balances));
    }

    [Fact]
    public void Mirpur_bazar_edit_to_1003_posts_a_one_taka_adjustment_for_Rafi()
    {
        var opening = Mirpur.OpeningEvents().ToArray();
        var edit = opening[0] with { Revision = 2, Expense = opening[0].Expense with { Total = 100300 } };
        var ledger = new Ledger([1, 2, 3, 4], [.. opening, edit]);
        var splits = Allocator.Split(edit.Expense.Id, edit.Expense.Total, edit.Expense.Mode, edit.Expense.Parts);
        Assert.Equal(new Allocation[] { new(2, 33434), new(3, 33433), new(4, 33433) }, splits);
        Assert.Equal(new long[] { -33334, 45000, -5000, -100 }, ledger.Explain(2).Select(e => e.Change));
        Assert.Equal(new long[] { 80300, 6566, -33433, -53433 }, new[] { 1, 2, 3, 4 }.Select(m => ledger.Balances[m]));
    }

    [Theory]
    [InlineData("12", 1200)]
    [InlineData(" 12 ", 1200)]
    [InlineData("1.5", 150)]
    [InlineData("0.01", 1)]
    [InlineData("1000.00", 100000)]
    [InlineData(" 001.20 ", 120)]
    public void Money_parse_accepts_valid_positive_amounts(string text, long expected)
    {
        Assert.Equal(expected, Money.Parse(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".5")]
    [InlineData("1.")]
    [InlineData("1.2.3")]
    [InlineData("-10")]
    [InlineData("+10")]
    [InlineData("1,000")]
    [InlineData("1.234")]
    [InlineData("0")]
    [InlineData("0.0")]
    [InlineData("0.00")]
    [InlineData("99999999999999999.99")]
    [InlineData("১২")]
    public void Money_parse_rejects_malformed_or_non_positive_amounts(string text)
    {
        Assert.Throws<ArgumentException>(() => Money.Parse(text));
    }

    [Fact]
    public void Planner_handles_empty_settled_unbalanced_and_exact_limit_boundary()
    {
        Assert.Throws<ArgumentNullException>(() => Planner.IsExact(null!));
        Assert.Empty(Planner.Plan(new Dictionary<int, long>()));
        Assert.Empty(Planner.Plan(new Dictionary<int, long> { [1] = 0, [2] = 0 }));
        Assert.Throws<ArgumentException>(() => Planner.Plan(new Dictionary<int, long> { [1] = 100, [2] = -99 }));

        long[] eightAmounts = [-8, -7, -5, 12, 8, -3, -2, 5];
        var eight = eightAmounts.Select((n, i) => (i + 1, n)).ToDictionary(p => p.Item1, p => p.n);
        Assert.True(Planner.IsExact(eight));
        Assert.Equal(5, Planner.Plan(eight).Length);

        long[] nineAmounts = [-8, -7, -5, 12, 8, -3, -2, 4, 1];
        var nine = nineAmounts.Select((n, i) => (i + 1, n)).ToDictionary(p => p.Item1, p => p.n);
        Assert.False(Planner.IsExact(nine));
        // Exact search would find 6 transfers; nine open accounts fall back to greedy (7).
        Assert.Equal(7, Planner.Plan(nine).Length);
    }
}
