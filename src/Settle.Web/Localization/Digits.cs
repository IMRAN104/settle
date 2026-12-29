using System.Globalization;
using System.Text;

namespace Settle.Web.Localization;

public static class Digits
{
    // Turns any Unicode decimal digit (Bengali ০-৯ included) into ASCII so typed amounts
    // reach Money.Parse and the share parser in the form they already accept.
    public static string ToAscii(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.All(char.IsAscii)) return text;
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            sb.Append(!char.IsAsciiDigit(c) && char.IsDigit(c) ? (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(c)) : c);
        return sb.ToString();
    }

    // .NET formats with ASCII digits for every culture; swap in the culture's own digits.
    public static string ToNative(string text, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(culture);
        var native = culture.NumberFormat.NativeDigits;
        if (native[0] == "0") return text;
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c)) sb.Append(native[c - '0']);
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
