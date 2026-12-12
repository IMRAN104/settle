using Settle.Domain;
using Xunit;

namespace Settle.Tests;

public class LedgerTests
{
    private static LedgerEvent Bill(int revision, int payer, long total, params int[] people) =>
        new(revision, DateTimeOffset.UnixEpoch, new(Guid.Empty, "Rent", payer, total, SplitMode.Equal,
            people.Select(p => new Portion(p, 1)).ToArray()));

    private static LedgerEvent WithId(LedgerEvent item, int id) =>
        item with { Expense = item.Expense with { Id = new Guid(id, 0, 0, new byte[8]) } };

    [Fact]
    public void Renaming_an_expense_posts_nothing()
    {
        var first = Bill(1, 1, 300, 1, 2, 3);
        var renamed = first with { Revision = 2, Expense = first.Expense with { Label = "House rent" } };
        var ledger = new Ledger([1, 2, 3], [first, renamed]);
        Assert.All(new[] { 1, 2, 3 }, m => Assert.All(ledger.Explain(m), e => Assert.Equal(1, e.Revision)));
        Assert.Equal("House rent", ledger.Expenses.Single().Expense.Label);
    }

    [Fact]
    public void Only_the_people_whose_share_changed_get_an_entry()
    {
        var first = new LedgerEvent(1, DateTimeOffset.UnixEpoch, new(Guid.Empty, "Rent", 1, 600, SplitMode.Exact,
            [new(1, 100), new(2, 200), new(3, 300)]));
        var edit = first with { Revision = 2, Expense = first.Expense with { Parts = [new(1, 100), new(2, 300), new(3, 200)] } };
        var ledger = new Ledger([1, 2, 3], [first, edit]);
        Assert.Single(ledger.Explain(1));
        Assert.Equal(new long[] { -200, -100 }, ledger.Explain(2).Select(e => e.Change));
        Assert.Equal(new long[] { -300, 100 }, ledger.Explain(3).Select(e => e.Change));
    }

    [Fact]
    public void Paying_only_for_yourself_leaves_no_trace()
    {
        var ledger = new Ledger([1, 2], [Bill(1, 1, 500, 1)]);
        Assert.Empty(ledger.Explain(1));
        Assert.Empty(ledger.Explain(2));
        Assert.Single(ledger.Expenses);
    }

    [Fact]
    public void Revisions_must_follow_on_from_the_last_one()
    {
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [Bill(2, 1, 100, 2)]));
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [Bill(1, 1, 100, 2), Bill(3, 2, 100, 1)]));
    }

    [Fact]
    public void Moving_the_largest_bill_to_another_payer_stays_in_range()
    {
        var first = Bill(1, 1, Allocator.MaxTotal, 2);
        var swap = Bill(2, 2, Allocator.MaxTotal, 1);
        var ledger = new Ledger([1, 2], [first, swap]);
        Assert.Equal(-Allocator.MaxTotal, ledger.Balances[1]);
        Assert.Equal(-2 * Allocator.MaxTotal, ledger.Explain(1).Last().Change);
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [Bill(1, 1, Allocator.MaxTotal + 1, 2)]));
    }

    [Fact]
    public void Expenses_keep_the_order_they_were_first_recorded()
    {
        var a = WithId(Bill(1, 1, 100, 2), 2);
        var b = WithId(Bill(1, 2, 100, 1), 1);
        var editA = a with { Revision = 2, Expense = a.Expense with { Total = 200 } };
        var ledger = new Ledger([1, 2], [a, b, editA]);
        Assert.Equal(new[] { a.Expense.Id, b.Expense.Id }, ledger.Expenses.Select(e => e.Expense.Id));
        Assert.Equal(2, ledger.Expenses.First().Revision);
    }

    [Fact]
    public void Duplicate_member_ids_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => new Ledger([1, 1], []));
    }

    [Fact]
    public void Balances_cannot_be_mutated_through_a_cast()
    {
        var ledger = new Ledger([1, 2], [Bill(1, 1, 200, 1, 2)]);
        Assert.False(ledger.Balances is Dictionary<int, long>);
        var asDict = Assert.IsAssignableFrom<IDictionary<int, long>>(ledger.Balances);
        Assert.Throws<NotSupportedException>(() => asDict[1] = 999);
        Assert.Equal(100, ledger.Balances[1]);
        Assert.Equal(-100, ledger.Balances[2]);
    }

    [Fact]
    public void Blank_labels_and_unknown_members_are_rejected()
    {
        var blank = Bill(1, 1, 100, 1, 2);
        blank = blank with { Expense = blank.Expense with { Label = "   " } };
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [blank]));
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [Bill(1, 9, 100, 1, 2)]));
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [Bill(1, 1, 100, 1, 9)]));
    }

    [Fact]
    public void Cumulative_balances_past_long_range_throw_overflow()
    {
        var a = WithId(Bill(1, 1, Allocator.MaxTotal, 2), 1);
        var b = WithId(Bill(1, 1, Allocator.MaxTotal, 2), 2);
        var c = WithId(Bill(1, 1, 2, 2), 3);
        Assert.Throws<OverflowException>(() => new Ledger([1, 2], [a, b, c]));
    }

    [Fact]
    public void Null_events_expenses_and_parts_are_rejected_and_empty_ledger_is_allowed()
    {
        var empty = new Ledger([], []);
        Assert.Empty(empty.Balances);
        Assert.Empty(empty.Expenses);

        Assert.Throws<ArgumentNullException>(() => new Ledger([1, 2], [null!]));
        Assert.Throws<ArgumentNullException>(() => new Ledger([1, 2], [new LedgerEvent(1, DateTimeOffset.UnixEpoch, null!)]));
        var noParts = new LedgerEvent(1, DateTimeOffset.UnixEpoch, new(Guid.Empty, "Rent", 1, 100, SplitMode.Equal, null!));
        Assert.Throws<ArgumentNullException>(() => new Ledger([1, 2], [noParts]));
    }

    [Fact]
    public void Expense_label_length_is_bounded()
    {
        var atLimit = Bill(1, 1, 100, 1, 2);
        atLimit = atLimit with { Expense = atLimit.Expense with { Label = new string('a', Ledger.MaxLabelLength) } };
        var ledger = new Ledger([1, 2], [atLimit]);
        Assert.Single(ledger.Expenses);

        var overLimit = atLimit with { Expense = atLimit.Expense with { Label = new string('a', Ledger.MaxLabelLength + 1) } };
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [overLimit]));

        var paddedOverLimit = atLimit with { Expense = atLimit.Expense with { Label = $" {new string('a', Ledger.MaxLabelLength)} " } };
        Assert.Throws<ArgumentException>(() => new Ledger([1, 2], [paddedOverLimit]));
    }

    [Fact]
    public void Replay_preserves_legacy_events_and_validates_incoming_revisions()
    {
        var longLabel = new string('x', Ledger.MaxLabelLength + 1);
        var legacy = new LedgerEvent(1, DateTimeOffset.UnixEpoch,
            new(Guid.Empty, longLabel, 1, 100, SplitMode.Equal, [new(1, 1), new(2, 0)]));

        var replayed = Ledger.Replay([1, 2], [legacy]);
        Assert.Equal(50, replayed.Balances[1]);
        Assert.Equal(-50, replayed.Balances[2]);

        var validEdit = new LedgerEvent(2, DateTimeOffset.UnixEpoch,
            new(Guid.Empty, "Short", 1, 200, SplitMode.Equal, [new(1, 1), new(2, 1)]));
        var corrected = Ledger.Replay([1, 2], [legacy], validEdit);
        Assert.Equal(100, corrected.Balances[1]);
        Assert.Equal(-100, corrected.Balances[2]);
        Assert.Equal(new long[] { 50, 50 }, corrected.Explain(1).Select(e => e.Change));

        var longEdit = validEdit with { Expense = validEdit.Expense with { Label = longLabel } };
        Assert.Throws<ArgumentException>(() => Ledger.Replay([1, 2], [legacy], longEdit));

        var zeroEqualEdit = validEdit with { Expense = validEdit.Expense with { Parts = [new(1, 1), new(2, 0)] } };
        Assert.Throws<ArgumentException>(() => Ledger.Replay([1, 2], [legacy], zeroEqualEdit));

        var zeroSharesLegacy = new LedgerEvent(1, DateTimeOffset.UnixEpoch,
            new(Guid.Empty, "Shares", 1, 100, SplitMode.Shares, [new(1, 1), new(2, 0)]));
        Assert.Throws<ArgumentException>(() => Ledger.Replay([1, 2], [zeroSharesLegacy]));
    }

    [Fact]
    public void Allocations_returns_current_read_only_split_including_legacy_zero_equal_portions()
    {
        var id = new Guid(42, 0, 0, new byte[8]);
        var legacy = new LedgerEvent(1, DateTimeOffset.UnixEpoch,
            new(id, "Legacy", 1, 100, SplitMode.Equal, [new(1, 1), new(2, 0)]));

        var replayed = Ledger.Replay([1, 2], [legacy]);
        var initial = replayed.Allocations(id);
        Assert.Equal(new Allocation[] { new(1, 50), new(2, 50) }, initial);
        Assert.False(initial is Allocation[]);
        var asList = Assert.IsAssignableFrom<IList<Allocation>>(initial);
        Assert.Throws<NotSupportedException>(() => asList[0] = new(1, 999));
        Assert.Throws<KeyNotFoundException>(() => replayed.Allocations(Guid.NewGuid()));

        var edit = new LedgerEvent(2, DateTimeOffset.UnixEpoch,
            new(id, "Corrected", 1, 300, SplitMode.Shares, [new(1, 1), new(2, 2)]));
        var corrected = Ledger.Replay([1, 2], [legacy], edit);
        Assert.Equal(new Allocation[] { new(1, 100), new(2, 200) }, corrected.Allocations(id));
    }
}
