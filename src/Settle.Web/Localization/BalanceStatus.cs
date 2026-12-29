namespace Settle.Web.Localization;

// A positive balance means the member receives money, a negative one that they owe.
public enum BalanceStatus
{
    Settled,
    Receives,
    Owes,
}

public static class BalanceStatuses
{
    public static BalanceStatus Of(long minor) => minor switch
    {
        > 0 => BalanceStatus.Receives,
        < 0 => BalanceStatus.Owes,
        _ => BalanceStatus.Settled,
    };

    // book.css colors: credit uses --success, debt the primary text color (owing is not an error), settled the secondary text color.
    public static string CssClass(this BalanceStatus status) => status switch
    {
        BalanceStatus.Receives => "credit",
        BalanceStatus.Owes => "debt",
        _ => "settled",
    };
}
