using System.Globalization;
using Microsoft.Extensions.Localization;
using Settle.Domain;
using Settle.Web.Data;

namespace Settle.Web.Localization;

// Display helpers for the current UI language. The format patterns come from the resources,
// the digits from the culture, so the domain keeps working in invariant ASCII text.
public static class Localized
{
    public static string Amount(this IStringLocalizer l, long minor) => Format(l, minor / 100m);

    public static string Taka(this IStringLocalizer l, long minor) => l["Amount.Taka", l.Amount(minor)];

    // Balances and changes always carry a sign: +12.00, -12.00 or 0.00.
    public static string SignedAmount(this IStringLocalizer l, long minor) => Sign(minor) + Format(l, Math.Abs(minor / 100m));

    // The sign leads the whole currency text: +Tk 12.00 or -১২.০০ টাকা.
    public static string SignedTaka(this IStringLocalizer l, long minor) =>
        Sign(minor) + l["Amount.Taka", Format(l, Math.Abs(minor / 100m))];

    public static string Status(this IStringLocalizer l, BalanceStatus status) => l[$"Balance.{status}"];

    private static string Sign(long minor) => minor switch { > 0 => "+", < 0 => "-", _ => "" };

    private static string Format(IStringLocalizer l, decimal value) =>
        Digits.ToNative(value.ToString(l["Format.Amount"], CultureInfo.CurrentCulture), CultureInfo.CurrentCulture);

    // Each language names its own time zone: English keeps UTC, Bengali shows Dhaka time on a
    // 12-hour clock led by the part of the day (রাত ১১:০০), the way a mess manager says it.
    // A pattern's tt stands for that part of the day rather than AM/PM.
    public static string Date(this IStringLocalizer l, DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, Zone(l["Format.TimeZone"])).DateTime;
        var culture = (CultureInfo)CultureInfo.CurrentCulture.Clone();
        culture.DateTimeFormat.AMDesignator = culture.DateTimeFormat.PMDesignator = l[$"DayPeriod.{DayPeriod(local.Hour)}"];
        return Digits.ToNative(local.ToString(l["Format.DateTime"], culture), CultureInfo.CurrentCulture);
    }

    // Bangladesh has kept UTC+6 without daylight saving since 2009, so a missing tz database
    // (a slim container image) falls back to that fixed offset.
    private static readonly TimeZoneInfo Dhaka = FindZone("Asia/Dhaka")
        ?? TimeZoneInfo.CreateCustomTimeZone("Asia/Dhaka", TimeSpan.FromHours(6), "Asia/Dhaka", "Asia/Dhaka");

    private static TimeZoneInfo Zone(string id) => id switch
    {
        "Asia/Dhaka" => Dhaka,
        _ => TimeZoneInfo.Utc,
    };

    private static TimeZoneInfo? FindZone(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (TimeZoneNotFoundException) { return null; }
        catch (InvalidTimeZoneException) { return null; }
    }

    // CLDR's Bengali day periods: ভোর 4-6, সকাল 6-12, দুপুর 12-16, বিকাল 16-18, সন্ধ্যা 18-20, রাত 20-4.
    internal static string DayPeriod(int hour) => hour switch
    {
        >= 4 and < 6 => "Dawn",
        >= 6 and < 12 => "Morning",
        >= 12 and < 16 => "Noon",
        >= 16 and < 18 => "Afternoon",
        >= 18 and < 20 => "Evening",
        _ => "Night",
    };

    public static string Number(this IStringLocalizer l, int value) =>
        Digits.ToNative(value.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);

    public static string Revision(this IStringLocalizer l, int revision) => l["Common.Revision", l.Number(revision)];

    public static string Mode(this IStringLocalizer l, SplitMode mode) => l[$"SplitMode.{mode}"];

    public static string Unit(this IStringLocalizer l, SplitMode mode) => mode switch
    {
        SplitMode.Shares or SplitMode.Exact or SplitMode.Percent => l[$"Unit.{mode}"],
        _ => throw new InvalidOperationException($"Unexpected split mode: {mode}")
    };

    public static string Title(this IStringLocalizer l, string page) => l["PageTitle", page];

    // Built-in categories show in the current language; custom and old free-text labels as typed.
    public static string Category(this IStringLocalizer l, string label) =>
        CategoryCatalog.TryGetBuiltIn(label, out var key) ? l[CategoryCatalog.ResourceKey(key)] : label;

    // Known validation messages are keyed by their English text, so a message the resources
    // do not know yet falls back to the original wording.
    public static string Message(this IStringLocalizer l, string message) => l[message];
}
