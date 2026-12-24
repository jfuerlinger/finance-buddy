using Microsoft.Data.Sqlite;
using Npgsql;

namespace FinanceBuddy.Banking.Tests;

/// <summary>Datenbankdatei, wie sie Finance Buddy vor dem Wechsel auf Postgres angelegt hat.</summary>
public static class SqliteFile
{
    /// <summary>Stand vor den Personen.</summary>
    public static void CreateV0(string path) => Run(path, ReadSchema("sqlite-v0.sql") + """
        INSERT INTO connections VALUES (3, 's', 'Testbank', 'AT', 'session-1', '2027-06-22T10:00:00Z');
        INSERT INTO accounts VALUES (5, 'hash-1', 'uid-1', 3, 'Girokonto', NULL, 'EUR', '2026-12-24T10:00:00Z');
        INSERT INTO balances VALUES (5, 'CLAV', 'EUR', '2026-12-24T10:00:00Z', 5000, NULL);
        INSERT INTO transactions (id, account_id, dedupe_key, status, booking_date, amount_minor, currency, counterparty)
        VALUES (8, 5, 'ref:R1|-1000EUR', 'BOOK', '2026-12-01', -1000, 'EUR', 'Supermarkt');
        """);

    /// <summary>Letzter Stand vor Postgres.</summary>
    public static void CreateV1(string path) => Run(path, ReadSchema("sqlite-v1.sql") + """
        PRAGMA user_version = 1;
        INSERT INTO people VALUES (1, 'Anna', 'app-anna'), (2, 'Ben', 'app-ben');
        INSERT INTO connections VALUES (3, 2, 's', 'Testbank', 'AT', 'session-1', '2027-06-22T10:00:00Z');
        INSERT INTO accounts VALUES (5, 'hash-1', 'uid-1', 3, 'Girokonto', 'AT611904300234573201', 'EUR', '2026-12-24T10:00:00Z');
        INSERT INTO account_owners VALUES (5, 1), (5, 2);
        INSERT INTO balances VALUES (5, 'CLAV', 'EUR', '2026-12-24T10:00:00Z', 5000, '2026-12-23');
        INSERT INTO transactions VALUES
            (8, 5, 'ref:R1|-1000EUR', 'BOOK', '2026-12-01', '2026-12-02', -1000, 'EUR', 'Bäckerei „Süß“', 'Zeile 1' || char(10) || 'Zeile 2',
             NULL, 'DE89370400440532013000', 'Karte', 'RF18', '5411'),
            (9, 5, 'ref:R0|-1000EUR', 'BOOK', '2026-11-30', NULL, -1000, 'EUR', NULL, NULL, '2026-12-24T10:00:00Z', NULL, NULL, NULL, NULL);
        INSERT INTO fetch_attempts VALUES (5, '2026-12-24T10:00:00Z');
        """);

    public static void Run(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static string ReadSchema(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));
}

public sealed class SqliteImportTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly TestDatabase _database = new();
    private readonly BankingStore _store;
    private readonly string _file;

    public SqliteImportTests()
    {
        _file = _folder.File("alt.db");
        _store = _database.OpenStore();
    }

    public void Dispose()
    {
        _store.Dispose();
        _database.Dispose();
        _folder.Dispose();
    }

    private object? Scalar(string sql)
    {
        using var connection = new NpgsqlConnection(_database.ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        return command.ExecuteScalar();
    }

    [Fact]
    public void Alle_Angaben_werden_uebernommen()
    {
        SqliteFile.CreateV1(_file);

        Assert.Equal(2, _store.ImportSqlite(_file));

        var account = Assert.Single(_store.GetAccounts());
        Assert.Equal((5, "uid-1", "Testbank", "Girokonto", "AT611904300234573201", "app-ben"),
            (account.Id, account.Uid, account.BankName, account.Name, account.Iban, account.ApplicationId));
        Assert.Equal((new DateTimeOffset(2027, 6, 22, 10, 0, 0, TimeSpan.Zero), Sample.Now), (account.ValidUntil, account.LastSyncedAt));
        Assert.Equal(["Anna", "Ben"], account.Owners);
        Assert.Equal(new StoredBalance("CLAV", 5000, "EUR", Sample.Now), Assert.Single(_store.GetLatestBalances(5)));
        Assert.Equal(new DateOnly(2026, 12, 23), Scalar("SELECT reference_date FROM test.balances"));
        Assert.Equal(
            new StoredTransaction("BOOK", new(2026, 12, 1), -1000, "EUR", "Bäckerei „Süß“", "Zeile 1\nZeile 2",
                new(2026, 12, 2), "DE89370400440532013000", "Karte", "RF18", "5411"),
            Assert.Single(_store.GetTransactions(5)));
        Assert.Equal(1, _store.CountFetchAttemptsSince(5, Sample.Now));
    }

    [Fact]
    public void Ausgeblendete_Buchungen_bleiben_ausgeblendet_erhalten()
    {
        SqliteFile.CreateV1(_file);

        _store.ImportSqlite(_file);

        Assert.Equal(Sample.Now.UtcDateTime, Scalar("SELECT removed_at FROM test.transactions WHERE id = 9"));
    }

    [Fact]
    public void Nach_der_Uebernahme_geht_der_Abruf_ohne_Verdopplung_weiter()
    {
        SqliteFile.CreateV1(_file);
        _store.ImportSqlite(_file);
        _store.SavePeople([Sample.Anna, Sample.Ben, new("Clara", "app-clara")]);

        var added = _store.SaveFetch(5, Sample.Now.AddDays(1), null, [Sample.Balance("60.00")],
            [Sample.Booked("10.00", "2026-12-01", "R1"), Sample.Booked("7.00", "2026-12-24", "R2")]);

        Assert.Equal(1, added);
        Assert.Equal(2, _store.GetTransactions(5).Count);
        Assert.Equal(["Anna", "Ben", "Clara"], _store.GetPeople().Select(p => p.Name));
    }

    [Fact]
    public void Datei_aus_der_Zeit_vor_den_Personen_gehoert_der_ersten_Person()
    {
        SqliteFile.CreateV0(_file);

        _store.ImportSqlite(_file);
        _store.SavePeople([Sample.Anna, Sample.Ben]);

        var account = Assert.Single(_store.GetAccounts());
        Assert.Equal(["Anna"], account.Owners);
        Assert.Equal("app-anna", account.ApplicationId);
        Assert.Equal("Supermarkt", Assert.Single(_store.GetTransactions(5)).Counterparty);
    }

    [Fact]
    public void Datei_darf_auch_erst_nach_dem_ersten_Start_dazukommen()
    {
        _store.SavePeople([Sample.Anna]);
        _store.SavePendingAuthorization(new PendingAuthorization("abgebrochen", new Aspsp("Testbank", "AT"), "app-anna"));
        SqliteFile.CreateV1(_file);

        Assert.Equal(2, _store.ImportSqlite(_file));

        Assert.Single(_store.GetAccounts());
    }

    [Fact]
    public void Vorhandene_Konten_werden_nie_ueberschrieben()
    {
        SqliteFile.CreateV1(_file);
        _store.ImportSqlite(_file);
        SqliteFile.Run(_file, "UPDATE accounts SET name = 'geändert'");

        Assert.Null(_store.ImportSqlite(_file));

        Assert.Equal("Girokonto", Assert.Single(_store.GetAccounts()).Name);
    }

    [Fact]
    public void Datei_ohne_Konten_aendert_nichts()
    {
        _store.SavePeople([Sample.Anna]);
        SqliteFile.CreateV1(_file);
        SqliteFile.Run(_file, """
            DELETE FROM fetch_attempts; DELETE FROM transactions; DELETE FROM balances; DELETE FROM account_owners; DELETE FROM accounts;
            """);

        Assert.Null(_store.ImportSqlite(_file));

        Assert.Equal([Sample.Anna], _store.GetPeople());
    }

    [Fact]
    public void Fehlende_Datei_ist_kein_Fehler_und_wird_nicht_angelegt()
    {
        Assert.Null(_store.ImportSqlite(_file));

        Assert.False(File.Exists(_file));
    }

    [Fact]
    public void Die_Datei_bleibt_unveraendert()
    {
        SqliteFile.CreateV1(_file);
        var before = File.ReadAllBytes(_file);

        _store.ImportSqlite(_file);

        Assert.Equal(before, File.ReadAllBytes(_file));
        Assert.Equal(["alt.db"], Directory.GetFiles(_folder.Path).Select(Path.GetFileName));
    }

    [Fact]
    public void Fehler_bei_der_Uebernahme_laesst_nichts_Halbes_zurueck()
    {
        SqliteFile.CreateV1(_file);
        SqliteFile.Run(_file, "UPDATE transactions SET booking_date = 'kaputt' WHERE id = 9");

        Assert.Throws<PostgresException>(() => _store.ImportSqlite(_file));

        Assert.Empty(_store.GetAccounts());
        Assert.Empty(_store.GetPeople());
    }
}
