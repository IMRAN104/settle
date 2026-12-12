using System.Security.Cryptography;
using System.Text;

namespace Settle.Domain;

public enum SplitMode { Equal, Shares, Exact, Percent }

public sealed record Portion(int Member, long Value);
public sealed record Allocation(int Member, long Minor);

public static class Allocator
{
    // A correction can move a whole bill from one payer to another, so one
    // revision may change a balance by twice the total. Half of long keeps that in range.
    public const long MaxTotal = long.MaxValue / 2;
    public const long PercentTotal = 10_000;

    // Percent inputs use basis points so a weight never depends on a rounded division.
    public static Allocation[] Split(Guid id, long total, SplitMode mode, IReadOnlyList<Portion> inputs) =>
        Split(id, total, mode, inputs, allowZeroEqual: false);

    internal static Allocation[] Split(Guid id, long total, SplitMode mode, IReadOnlyList<Portion> inputs,
        bool allowZeroEqual)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (total <= 0 || inputs.Count == 0)
            throw new ArgumentException("Enter an amount and choose at least one person.");
        if (total > MaxTotal)
            throw new ArgumentException("The amount is too large.");
        if (!Enum.IsDefined(mode) || inputs.Any(p => p.Value < 0) ||
            inputs.Select(p => p.Member).Distinct().Count() != inputs.Count)
            throw new ArgumentException("Check the split mode, people and amounts.");
        if (!(allowZeroEqual && mode == SplitMode.Equal) && inputs.Any(p => p.Value == 0))
            throw new ArgumentException("Give everyone sharing the expense a portion above zero, or leave them out.");

        var weights = inputs.Select(p => mode == SplitMode.Equal ? 1L : p.Value).ToArray();
        var sum = weights.Aggregate((Int128)0, (s, n) => s + n);
        if (mode == SplitMode.Exact && sum != total)
            throw new ArgumentException("The split must account for the full amount.");
        if (mode == SplitMode.Percent && sum != PercentTotal)
            throw new ArgumentException("Percentages must add up to 100.00.");
        if (mode == SplitMode.Exact)
            return inputs.Select(p => new Allocation(p.Member, p.Value)).OrderBy(p => p.Member).ToArray();

        var rows = inputs.Select((p, i) =>
        {
            var product = (Int128)total * weights[i];
            var key = FormattableString.Invariant($"{id:N}/{p.Member}");
            return new
            {
                p.Member, Floor = (long)(product / sum), Remainder = product % sum,
                Tie = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(key)))
            };
        }).OrderByDescending(p => p.Remainder).ThenBy(p => p.Tie, StringComparer.Ordinal).ThenBy(p => p.Member).ToArray();

        var spare = total - rows.Sum(p => p.Floor);
        return rows.Select((p, i) => new Allocation(p.Member, p.Floor + (i < spare ? 1 : 0)))
            .OrderBy(p => p.Member).ToArray();
    }
}
