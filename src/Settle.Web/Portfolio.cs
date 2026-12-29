namespace Settle.Web;

public sealed record Project(string Name, string Url, bool IsCurrent = false);

// Author identity and the shared project links used by the header and footer (BRAND.md sections 7 and 8).
public static class Portfolio
{
    public const string Author = "Imran Emon";
    public const string Product = "Settle";
    public const string Url = "https://demos.imranemon.xyz/";
    public const string GitHub = "https://github.com/IMRAN104";
    public const string Source = "https://github.com/IMRAN104/Settle";

    public static IReadOnlyList<Project> Projects { get; } =
    [
        new("ShadowDiff", "https://shadowdiff.demos.imranemon.xyz/"),
        new("SeatHold", "https://seathold.demos.imranemon.xyz/"),
        new("DeedLog", "https://deedlog.demos.imranemon.xyz/"),
        new(Product, "/", IsCurrent: true),
    ];
}
