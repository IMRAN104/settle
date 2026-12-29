using System.Globalization;
using Microsoft.AspNetCore.Localization;

namespace Settle.Web.Localization;

public static class Languages
{
    public const string Default = "en";
    public const string ResourcesPath = "Resources";

    // Adding a language: add its culture name here and a Resources/SharedResource.<culture>.resx.
    public static IReadOnlyList<CultureInfo> Supported { get; } =
        [CultureInfo.GetCultureInfo(Default), CultureInfo.GetCultureInfo("bn")];

    // Switcher labels per BRAND.md: the short code for English, the native name for the rest.
    public static string Label(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return culture.Name == Default ? culture.Name.ToUpperInvariant() : NativeName(culture);
    }

    public static string NativeName(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return culture.TextInfo.ToTitleCase(culture.NativeName);
    }

    public static bool IsSupported(string? culture) =>
        culture is not null && Supported.Any(c => string.Equals(c.Name, culture, StringComparison.OrdinalIgnoreCase));

    public static IServiceCollection AddSettleLocalization(this IServiceCollection services) =>
        services.AddLocalization(o => o.ResourcesPath = ResourcesPath);

    // Only the cookie decides the language, so English stays the default for every visitor.
    public static RequestLocalizationOptions RequestOptions()
    {
        var options = new RequestLocalizationOptions
        {
            DefaultRequestCulture = new RequestCulture(Default),
            SupportedCultures = [.. Supported],
            SupportedUICultures = [.. Supported],
        };
        options.RequestCultureProviders = [new CookieRequestCultureProvider()];
        return options;
    }
}
