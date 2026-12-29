using Microsoft.AspNetCore.Localization;

namespace Settle.Web.Localization;

// GET /culture?culture=bn&returnUrl=/groups/1 stores the choice in the culture cookie and
// sends the browser back. The full page load starts a new circuit in the chosen language.
public static class CultureEndpoint
{
    public const string Path = "/culture";

    public static IEndpointConventionBuilder MapCultureEndpoint(this IEndpointRouteBuilder app) =>
        app.MapGet(Path, (HttpContext context, string? culture, string? returnUrl) => Switch(context, culture, returnUrl));

    public static void Switch(HttpContext context, string? culture, string? returnUrl)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Languages.IsSupported(culture))
        {
            context.Response.Cookies.Append(
                CookieRequestCultureProvider.DefaultCookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(culture!.ToLowerInvariant())),
                new CookieOptions
                {
                    MaxAge = TimeSpan.FromDays(365),
                    IsEssential = true,
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = context.Request.IsHttps,
                    Path = "/",
                });
        }
        context.Response.Redirect(IsLocal(returnUrl) ? returnUrl! : "/");
    }

    // Same rule as ASP.NET Core's local URL check: a single leading slash, no scheme or host,
    // no protocol-relative "//" or "/\" forms and no control characters.
    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' &&
        (url.Length == 1 || (url[1] != '/' && url[1] != '\\')) &&
        !url.Any(char.IsControl);
}
