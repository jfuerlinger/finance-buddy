namespace FinanceBuddy.Web;

/// <summary>Hell, dunkel oder wie das Gerät. Ohne Wahl gilt hell, wie im Design-System. Die Wahl steht in einem Cookie, damit die Seite schon richtig ankommt.</summary>
public static class Themes
{
    private const string Cookie = "theme";

    public static readonly IReadOnlyList<(string Id, string Name)> All =
        [("light", "Hell"), ("dark", "Dunkel"), ("system", "Wie das Gerät")];

    public static string Read(HttpRequest request) => Known(request.Cookies[Cookie]);

    public static void Save(HttpResponse response, string? theme) => response.Cookies.Append(Cookie, Known(theme), new CookieOptions
    {
        MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Lax, HttpOnly = true, IsEssential = true,
    });

    private static string Known(string? theme) => All.Any(t => t.Id == theme) ? theme! : All[0].Id;
}
