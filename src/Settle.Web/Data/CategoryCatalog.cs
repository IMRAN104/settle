using System.Text;

namespace Settle.Web.Data;

// Built-in mess categories. An expense stores "category:<key>" for these, so the saved value
// stays the same whichever language the page is in; names come from Category.<key> resources.
// Any other label (a group's custom category or an old free-text label) is shown as typed.
public static class CategoryCatalog
{
    public const string Prefix = "category:";

    public static IReadOnlyList<string> BuiltInKeys { get; } =
        ["bazar", "rice", "gas", "electricity", "water", "internet", "rent", "maid", "transport", "repairs", "misc"];

    public static string Code(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!BuiltInKeys.Contains(key, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown built-in category.");
        return Prefix + key;
    }

    public static bool TryGetBuiltIn(string? label, out string key)
    {
        key = "";
        if (label is null || !label.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var candidate = label[Prefix.Length..];
        if (!BuiltInKeys.Contains(candidate, StringComparer.Ordinal)) return false;
        key = candidate;
        return true;
    }

    public static string ResourceKey(string key) => "Category." + key;

    // Names typed on different keyboards can differ only in Unicode composition, so compare
    // composed text. Bangla vowel signs are kept: they change the word.
    public static string Normalize(string? name) => (name ?? "").Trim().Normalize(NormalizationForm.FormC);

    // Search text also drops the invisible joiners (ZWNJ U+200C, ZWJ U+200D) that some Bangla
    // keyboards insert, for example in র‍্যা. The older spelling of khanda ta, ta + virama + ZWJ
    // (U+09A4 U+09CD U+200D), becomes ৎ (U+09CE) first, so that spelling of বিদ্যুৎ বিল still finds it.
    // Stored names keep what was typed.
    public static string SearchKey(string? name) => Normalize(name)
        .Replace("\u09A4\u09CD\u200D", "\u09CE")
        .Replace("\u200C", "").Replace("\u200D", "")
        .Trim();

    public static bool SameName(string? a, string? b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
}
