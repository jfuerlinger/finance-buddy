using FinanceBuddy.Tools;

namespace FinanceBuddy.Cli;

/// <summary>Adresse von Finance Buddy und die Anmeldung dort.</summary>
public sealed record Settings(Uri Address, string LoginFile)
{
    public static Settings FromEnvironment(Func<string, string?> read)
    {
        var address = read("FINANCE_BUDDY_URL") is { Length: > 0 } url ? url : "https://localhost:7443";
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && IsSafe(uri)
            ? new Settings(uri, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".finance-buddy", "login.json"))
            : throw new ToolException("FINANCE_BUDDY_URL muss mit https:// beginnen.");
    }

    /// <summary>Tokens und Kontodaten gehen nur verschlüsselt oder innerhalb dieses Geräts über die Leitung.</summary>
    public static bool IsSafe(Uri address) => address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback;

    public Login CreateLogin() =>
        new(new HttpClient(CreateHandler()) { Timeout = TimeSpan.FromSeconds(30) }, Address, LoginFile, TimeProvider.System);

    public ApiClient CreateApi() =>
        new(new HttpClient(new LoginHandler(CreateLogin(), CreateHandler())) { BaseAddress = Address, Timeout = TimeSpan.FromMinutes(5) });

    private static SocketsHttpHandler CreateHandler() => new() { AllowAutoRedirect = false };
}
