using System.Globalization;

namespace Settle.Domain;

public static class Money
{
    private const string PositiveAmountMessage = "Enter a positive amount with up to two decimal places.";

    public static long Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Trim().Split('.');
        if (parts.Length > 2 || parts[0].Length == 0 ||
            parts.Any(part => part.Any(c => !char.IsAsciiDigit(c))) ||
            (parts.Length == 2 && parts[1].Length is 0 or > 2))
            throw new ArgumentException(PositiveAmountMessage);

        var fraction = parts.Length == 2 ? parts[1].PadRight(2, '0') : "00";
        if (!long.TryParse(parts[0] + fraction, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            throw new ArgumentException("The amount is too large.");
        if (value == 0)
            throw new ArgumentException(PositiveAmountMessage);
        return value;
    }

    public static string Format(long minor) => (minor / 100m).ToString("0.00", CultureInfo.InvariantCulture);
}
