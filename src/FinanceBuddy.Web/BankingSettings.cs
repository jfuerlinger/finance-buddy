using FinanceBuddy.Banking;
using FinanceBuddy.Banking.Demo;

namespace FinanceBuddy.Web;

/// <summary>Einstellung fehlt oder ist falsch, die Meldung sagt, was zu tun ist.</summary>
public sealed class SettingsException(string message) : Exception(message);

/// <param name="PrivateKeyPaths">Pfad zum privaten Schlüssel je Application ID.</param>
public sealed record BankingSettings(
    bool UseDemoBank, string Folder, string ConnectionString, string RedirectUrl,
    IReadOnlyList<PersonSettings> People, IReadOnlyDictionary<string, string> PrivateKeyPaths)
{
    public static BankingSettings From(IConfiguration configuration)
    {
        // Außerhalb des Repositorys, damit weder Schlüssel noch Kontodaten versehentlich eingecheckt werden.
        var folder = Value(configuration, "Storage:Folder")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".finance-buddy");
        var useDemoBank = configuration.GetValue("EnableBanking:UseDemoBank", false);
        var configured = useDemoBank ? [] : ReadPeople(configuration, folder);

        return new BankingSettings(
            useDemoBank,
            folder,
            Value(configuration, "ConnectionStrings:financebuddy")
                ?? throw new SettingsException("ConnectionStrings:financebuddy fehlt, die Verbindung zur Postgres-Datenbank. Siehe README.md."),
            Value(configuration, "EnableBanking:RedirectUrl") ?? "https://localhost:7443/callback",
            useDemoBank ? DemoBankHandler.People : [.. configured.Select(p => p.Person)],
            configured.ToDictionary(p => p.Person.ApplicationId, p => p.KeyPath));
    }

    private static List<(PersonSettings Person, string KeyPath)> ReadPeople(IConfiguration configuration, string folder)
    {
        var people = configuration.GetSection("EnableBanking:People").GetChildren().Select(entry =>
        {
            var name = Value(entry, "Name")
                ?? throw new SettingsException($"{entry.Path}:Name fehlt. Siehe docs/enable-banking.md.");
            var applicationId = Value(entry, "ApplicationId")
                ?? throw new SettingsException($"{entry.Path}:ApplicationId fehlt. Siehe docs/enable-banking.md.");
            return (new PersonSettings(name, applicationId), Value(entry, "PrivateKeyPath") ?? Path.Combine(folder, applicationId + ".pem"));
        }).ToList();

        // Bisherige Einstellung für genau eine Person.
        if (people.Count == 0 && Value(configuration, "EnableBanking:ApplicationId") is { } single)
            people.Add((new PersonSettings("Person 1", single),
                Value(configuration, "EnableBanking:PrivateKeyPath") ?? Path.Combine(folder, "private-key.pem")));

        if (people.DistinctBy(p => p.Item1.Name, StringComparer.OrdinalIgnoreCase).Count() < people.Count
            || people.DistinctBy(p => p.Item1.ApplicationId).Count() < people.Count)
            throw new SettingsException("Unter EnableBanking:People braucht jede Person einen eigenen Namen und eine eigene ApplicationId.");

        return people;
    }

    /// <summary>Die Demobank bekommt ein eigenes Schema, damit erfundene und echte Daten getrennt bleiben.</summary>
    public BankingStore OpenStore(ILogger<BankingStore> logger)
    {
        var store = new BankingStore(ConnectionString, UseDemoBank ? "demo" : "haushalt");
        try
        {
            // Datei aus der Zeit vor Postgres.
            if (store.ImportSqlite(Path.Combine(Folder, UseDemoBank ? "demo.db" : "finance-buddy.db")) is { } imported)
                logger.LogInformation("Daten aus der bisherigen SQLite-Datei übernommen, {Count} Umsätze.", imported);
            store.SavePeople(People);
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    /// <summary>Für Abfragen, die keiner Person gehören, etwa die Liste der Banken.</summary>
    public string AnyApplicationId => People.Count > 0
        ? People[0].ApplicationId
        : throw new SettingsException("Es ist noch keine Person eingerichtet. Siehe docs/enable-banking.md.");

    public string CreateToken(string applicationId, TimeProvider time)
    {
        if (!PrivateKeyPaths.TryGetValue(applicationId, out var path))
            throw new SettingsException("Die Person zu dieser Freigabe ist nicht mehr eingerichtet. Siehe docs/enable-banking.md.");
        if (!File.Exists(path))
            throw new SettingsException($"Der private Schlüssel fehlt unter {path}. Siehe docs/enable-banking.md.");

        return new TokenFactory(applicationId, File.ReadAllText(path), time).Create();
    }

    /// <summary>Datei mit dem Bitpanda-Schlüssel einer Person. Gibt es sie, ist das Depot eingerichtet.</summary>
    public string BitpandaKeyPath(string person) => Path.Combine(Folder, $"bitpanda-{person}.key");

    /// <summary>Personen mit eingerichtetem Bitpanda-Zugang.</summary>
    public IReadOnlyList<string> BitpandaOwners =>
        [.. People.Select(p => p.Name).Where(name => UseDemoBank ? name == DemoBitpandaHandler.Owner : File.Exists(BitpandaKeyPath(name)))];

    public string ReadBitpandaKey(string person)
    {
        var path = BitpandaKeyPath(person);
        var key = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        // Ein Zeilenumbruch oder Leerzeichen mitten im Schlüssel wäre im Header ungültig.
        return key.Length > 0 && key.All(c => c is > ' ' and <= '~')
            ? key
            : throw new SettingsException($"Unter {path} liegt kein brauchbarer Bitpanda-Schlüssel. Siehe docs/bitpanda.md.");
    }

    private static string? Value(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value ? value : null;
}
