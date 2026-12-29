using System.Globalization;
using Settle.Domain;
using Settle.Web.Localization;

namespace Settle.Web.Data;

public static class PortionInput
{
    public static long ParseWeight(SplitMode mode, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (mode == SplitMode.Equal)
            return 1;
        text = Digits.ToAscii(text);
        return mode switch
        {
            SplitMode.Shares => long.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
                ? n
                : throw new ArgumentException("Each share count must be a positive whole number."),
            SplitMode.Exact or SplitMode.Percent => Money.Parse(text),
            _ => throw new ArgumentException("Check the split mode, people and amounts.")
        };
    }
}
