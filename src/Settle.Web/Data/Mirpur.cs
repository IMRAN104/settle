using Settle.Domain;

namespace Settle.Web.Data;

public static class Mirpur
{
    public static readonly string[] Members = ["Imran", "Rafi", "Nabil", "Hasan"];

    public static IEnumerable<LedgerEvent> OpeningEvents()
    {
        yield return Bill(1, "Friday bazar", 1, 100000, [2, 3, 4]);
        yield return Bill(2, "Electricity", 2, 60000, [1, 2, 3, 4]);
        yield return Bill(3, "Cooking gas", 3, 20000, [1, 2, 3, 4]);
    }

    private static LedgerEvent Bill(int day, string label, int payer, long minor, int[] people)
    {
        var id = new Guid(day, 0, 0, new byte[8]);
        return new(1, new DateTimeOffset(2026, 1, day, 12, 0, 0, TimeSpan.Zero),
            new(id, label, payer, minor, SplitMode.Equal, people.Select(p => new Portion(p, 1)).ToArray()));
    }
}
