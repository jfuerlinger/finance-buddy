using FinanceBuddy.Banking;

namespace FinanceBuddy.Web;

/// <summary>Einstellung fehlt oder ist falsch, die Meldung sagt, was zu tun ist.</summary>
public sealed class SettingsException(string message) : Exception(message);

public sealed record BankingSettings(bool UseDemoBank, string Folder, string RedirectUrl, string? ApplicationId, string PrivateKeyPath)
{
    public static BankingSettings From(IConfiguration configuration)
    {
        // Außerhalb des Repositorys, damit weder Schlüssel noch Kontodaten versehentlich eingecheckt werden.
        var folder = Value(configuration, "Storage:Folder")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".finance-buddy");

        return new BankingSettings(
            configuration.GetValue("EnableBanking:UseDemoBank", false),
            folder,
            Value(configuration, "EnableBanking:RedirectUrl") ?? "https://localhost:7443/callback",
            Value(configuration, "EnableBanking:ApplicationId"),
            Value(configuration, "EnableBanking:PrivateKeyPath") ?? Path.Combine(folder, "private-key.pem"));
    }

    /// <summary>Die Demobank bekommt eine eigene Datei, damit erfundene und echte Daten getrennt bleiben.</summary>
    public BankingStore OpenStore()
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(Folder);
        else
            Directory.CreateDirectory(Folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        return new BankingStore(Path.Combine(Folder, UseDemoBank ? "demo.db" : "finance-buddy.db"));
    }

    public string CreateToken(TimeProvider time)
    {
        if (ApplicationId is null)
            throw new SettingsException("EnableBanking:ApplicationId fehlt. Siehe docs/enable-banking.md.");
        if (!File.Exists(PrivateKeyPath))
            throw new SettingsException($"Der private Schlüssel fehlt unter {PrivateKeyPath}. Siehe docs/enable-banking.md.");

        return new TokenFactory(ApplicationId, File.ReadAllText(PrivateKeyPath), time).Create();
    }

    private static string? Value(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value ? value : null;
}
