using System.Resources;
using System.Text;
using Microsoft.Extensions.Localization;
using Settle.Web.Localization;

namespace Settle.Web.Data;

public enum CategoryKind { BuiltIn, Custom, Legacy }

// A picker row: the label an expense stores, its name in the current language, and the
// normalized names a search can find it by.
public sealed record CategoryOption(string Value, string Name, CategoryKind Kind, IReadOnlyList<string> SearchNames)
{
    public bool Matches(string query) =>
        query.Length == 0 || SearchNames.Any(n => n.Contains(query, StringComparison.OrdinalIgnoreCase));
}

public static class CategoryOptions
{
    private static readonly ResourceManager Resources = new(
        $"{typeof(SharedResource).Namespace}.{Languages.ResourcesPath}.{nameof(SharedResource)}", typeof(SharedResource).Assembly);

    // Readers search in whichever script they type, so a built-in answers to its name in
    // every supported language, not only the one on screen.
    public static IReadOnlyList<string> BuiltInNames(string key) =>
    [
        .. Languages.Supported
            .Select(c => Resources.GetString(CategoryCatalog.ResourceKey(key), c))
            .OfType<string>()
            .Select(CategoryCatalog.SearchKey)
            .Distinct(StringComparer.Ordinal)
    ];

    // Built-ins in brief order, then the group's own names, then the expense's old label as
    // typed, so editing an old expense can keep it.
    public static IReadOnlyList<CategoryOption> Build(IStringLocalizer l, IEnumerable<string> custom, string? current)
    {
        var options = CategoryCatalog.BuiltInKeys
            .Select(k => new CategoryOption(CategoryCatalog.Code(k), l[CategoryCatalog.ResourceKey(k)], CategoryKind.BuiltIn, BuiltInNames(k)))
            .ToList();
        foreach (var name in custom)
        {
            if (!options.Any(o => o.Kind == CategoryKind.Custom && CategoryCatalog.SameName(o.Value, name)))
                options.Add(new(name, name, CategoryKind.Custom, [CategoryCatalog.SearchKey(name)]));
        }
        if (!string.IsNullOrWhiteSpace(current) && !options.Any(o => string.Equals(o.Value, current, StringComparison.Ordinal)))
            options.Add(new(current, current, CategoryKind.Legacy, [CategoryCatalog.SearchKey(current)]));
        return options;
    }

    public static IReadOnlyList<CategoryOption> Filter(IEnumerable<CategoryOption> options, string? query)
    {
        var normalized = CategoryCatalog.SearchKey(query);
        return [.. options.Where(o => o.Matches(normalized))];
    }

    // Splits a visible name around the first match so the picker can mark it.
    public static (string Before, string Match, string After)? Highlight(string name, string? query)
    {
        var normalized = CategoryCatalog.SearchKey(query);
        if (normalized.Length == 0) return null;
        var text = name.Normalize(NormalizationForm.FormC);
        var at = text.IndexOf(normalized, StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : (text[..at], text.Substring(at, normalized.Length), text[(at + normalized.Length)..]);
    }

    // The stored label a typed name already stands for: a built-in by any of its names, or one
    // of the group's own names. Null means the name is new.
    // Text with nothing visible stands for no name, even if an old row has an invisible one.
    public static string? Resolve(IEnumerable<CategoryOption> options, string? typed)
    {
        var key = CategoryCatalog.SearchKey(typed);
        if (key.Length == 0) return null;
        return options.FirstOrDefault(o => o.Kind != CategoryKind.Legacy &&
            o.SearchNames.Any(n => CategoryCatalog.SameName(n, key)))?.Value;
    }
}
