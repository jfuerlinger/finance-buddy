using Microsoft.Data.Sqlite;

namespace FinanceBuddy.Banking.Tests;

public sealed class BankingStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly BankingStore _store;

    public BankingStoreTests()
    {
        _store = new BankingStore(_folder.File("test.db"));
        _store.SavePeople([Sample.Anna, Sample.Ben]);
    }

    public void Dispose()
    {
        _store.Dispose();
        _folder.Dispose();
    }

    private StoredAccount LinkAccount(string uid = "uid-1", string sessionId = "session-1", string state = "state-1", string person = "app-anna")
    {
        _store.SavePendingAuthorization(new PendingAuthorization(state, new Aspsp("Testbank", "AT"), person));
        _store.SaveSession(Sample.Session(uid, sessionId), state);
        return Assert.Single(_store.GetAccounts());
    }

    private int Save(StoredAccount account, DateOnly? from, params Transaction[] transactions) =>
        _store.SaveFetch(account.Id, Sample.Now, from, [Sample.Balance("100.00")], transactions);

    [Fact]
    public void Erneute_Freigabe_behaelt_das_Konto_und_uebernimmt_die_neue_Kennung()
    {
        var first = LinkAccount();
        var second = LinkAccount("uid-2", "session-2", "state-2");

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("uid-2", second.Uid);
    }

    [Fact]
    public void Gemeinschaftskonto_bleibt_ein_Konto_mit_zwei_Personen()
    {
        var account = LinkAccount();
        Save(account, null, Sample.Booked("10.00", "2026-12-01", "R1"));

        var joint = LinkAccount("uid-ben", "session-2", "state-2", "app-ben");

        Assert.Equal(account.Id, joint.Id);
        Assert.Equal(["Anna", "Ben"], joint.Owners);
        Assert.Equal(("uid-ben", "app-ben"), (joint.Uid, joint.ApplicationId));
        Assert.Single(_store.GetTransactions(joint.Id));
    }

    [Fact]
    public void Umbenannte_Person_behaelt_ihre_Konten()
    {
        LinkAccount();

        _store.SavePeople([Sample.Anna with { Name = "Anna Maria" }, Sample.Ben]);

        Assert.Equal(["Anna Maria"], Assert.Single(_store.GetAccounts()).Owners);
    }

    [Fact]
    public void Neue_Anwendung_derselben_Person_behaelt_ihre_Konten()
    {
        LinkAccount();

        _store.SavePeople([Sample.Anna with { ApplicationId = "app-neu" }, Sample.Ben]);

        var account = Assert.Single(_store.GetAccounts());
        Assert.Equal("app-neu", account.ApplicationId);
        Assert.Equal(["Anna"], account.Owners);
    }

    [Fact]
    public void Freigabe_ist_nur_einmal_einloesbar()
    {
        LinkAccount();

        Assert.Null(_store.FindPendingAuthorization("state-1"));
    }

    [Fact]
    public void Derselbe_Umsatz_wird_nur_einmal_gespeichert()
    {
        var account = LinkAccount();

        Assert.Equal(1, Save(account, null, Sample.Booked("10.00", "2026-12-01", "R1")));
        Assert.Equal(0, Save(account, null, Sample.Booked("10.00", "2026-12-01", "R1", text: "Text ergänzt")));

        Assert.Equal("Text ergänzt", Assert.Single(_store.GetTransactions(account.Id)).Description);
    }

    [Fact]
    public void Zwei_gleiche_Einkaeufe_ohne_Referenz_bleiben_zwei_Umsaetze()
    {
        var account = LinkAccount();
        var coffee = Sample.Booked("3.50", "2026-12-01");

        Assert.Equal(2, Save(account, null, coffee, coffee));
        Assert.Equal(0, Save(account, null, coffee, coffee));

        Assert.Equal(2, _store.GetTransactions(account.Id).Count);
    }

    [Fact]
    public void Gleiche_Referenz_mit_anderem_Betrag_ist_ein_eigener_Umsatz()
    {
        var account = LinkAccount();

        Assert.Equal(2, Save(account, null,
            Sample.Booked("10.00", "2026-12-01", "R1"), Sample.Booked("0.50", "2026-12-01", "R1")));
    }

    [Fact]
    public void Vorgemerkte_Umsaetze_werden_bei_jedem_Abruf_ersetzt()
    {
        var account = LinkAccount();
        Save(account, null, Sample.Pending("20.00", "2026-12-23"));

        Save(account, null, Sample.Booked("20.00", "2026-12-24", "R1"));

        Assert.Equal("BOOK", Assert.Single(_store.GetTransactions(account.Id)).Status);
    }

    [Fact]
    public void Von_der_Bank_ersetzte_Buchung_im_Zeitraum_verschwindet()
    {
        var account = LinkAccount();
        Save(account, null, Sample.Booked("9.00", "2026-10-01", "alt"), Sample.Booked("20.00", "2026-12-20", "autorisierung"));

        Save(account, new DateOnly(2026, 11, 24), Sample.Booked("20.00", "2026-12-22", "endgueltig"));

        Assert.Equal([new DateOnly(2026, 12, 22), new DateOnly(2026, 10, 1)],
            _store.GetTransactions(account.Id).Select(t => t.BookingDate!.Value));
    }

    [Fact]
    public void Wieder_gelieferte_Buchung_erscheint_erneut()
    {
        var account = LinkAccount();
        var from = new DateOnly(2026, 11, 24);
        var first = Sample.Booked("20.00", "2026-12-20", "R1");
        var other = Sample.Booked("5.00", "2026-12-21", "R2");
        Save(account, from, first, other);
        Save(account, from, other);

        Save(account, from, first, other);

        Assert.Equal(2, _store.GetTransactions(account.Id).Count);
    }

    [Fact]
    public void Leere_Antwort_entfernt_keine_Buchungen()
    {
        var account = LinkAccount();
        Save(account, null, Sample.Booked("10.00", "2026-12-20", "R1"));

        Save(account, new DateOnly(2026, 11, 24));

        Assert.Single(_store.GetTransactions(account.Id));
    }

    [Fact]
    public void Ohne_Startdatum_bleiben_aeltere_Buchungen_als_die_gelieferten_erhalten()
    {
        var account = LinkAccount();
        Save(account, null, Sample.Booked("9.00", "2026-01-01", "alt"));

        Save(account, null, Sample.Booked("10.00", "2026-12-20", "neu"));

        Assert.Equal(2, _store.GetTransactions(account.Id).Count);
    }

    [Fact]
    public void Jeder_Abruf_speichert_einen_Saldostand_und_zeigt_den_letzten()
    {
        var account = LinkAccount();
        _store.SaveFetch(account.Id, Sample.Now, null, [Sample.Balance("100.00")], []);
        _store.SaveFetch(account.Id, Sample.Now.AddDays(1), null, [Sample.Balance("90.00")], []);

        Assert.Equal(9000, Assert.Single(_store.GetLatestBalances(account.Id)).AmountMinor);
        Assert.Equal(Sample.Now.AddDays(1), Assert.Single(_store.GetAccounts()).LastSyncedAt);
    }

    [Fact]
    public void Fehler_beim_Speichern_laesst_nichts_Halbes_zurueck()
    {
        var account = LinkAccount();

        Assert.Throws<FormatException>(() => Save(account, null,
            Sample.Booked("10.00", "2026-12-01", "R1"), Sample.Booked("kaputt", "2026-12-01", "R2")));

        Assert.Empty(_store.GetTransactions(account.Id));
        Assert.Empty(_store.GetLatestBalances(account.Id));
    }

    [Fact]
    public void Konto_der_Gegenseite_und_Bankangaben_werden_gespeichert()
    {
        var account = LinkAccount();
        var item = Sample.Booked("10.00", "2026-12-01", "R1") with
        {
            CreditorAccount = new AccountIdentification("DE89370400440532013000"),
            DebtorAccount = new AccountIdentification("AT611904300234573201"),
            BankTransactionCode = new BankTransactionCode("SEPA-Überweisung", "PMNT", "ICDT"),
            ReferenceNumber = "RF18",
            MerchantCategoryCode = "5411",
        };

        Save(account, null, item, item with { CreditDebitIndicator = "CRDT", EntryReference = "R2" });

        var stored = _store.GetTransactions(account.Id);
        Assert.Equal(["DE89370400440532013000", "AT611904300234573201"], stored.Select(t => t.CounterpartyAccount));
        Assert.Equal(("SEPA-Überweisung", "RF18", "5411"), (stored[0].BankCode, stored[0].Reference, stored[0].MerchantCategory));
    }

    [Fact]
    public void Gegenkonto_ohne_IBAN_nutzt_die_andere_Kennung()
    {
        var account = LinkAccount();

        Save(account, null, Sample.Booked("10.00", "2026-12-01", "R1") with
        {
            CreditorAccount = new AccountIdentification(null, new OtherIdentification("12345", "BBAN")),
        });

        Assert.Equal("12345", Assert.Single(_store.GetTransactions(account.Id)).CounterpartyAccount);
    }

    [Fact]
    public void Erneuter_Abruf_ergaenzt_fehlende_Angaben_ohne_den_Umsatz_zu_verdoppeln()
    {
        var account = LinkAccount();
        var item = Sample.Booked("10.00", "2026-12-01"); // ohne Referenz der Bank
        Save(account, null, item);

        Assert.Equal(0, Save(account, null, item with { CreditorAccount = new AccountIdentification("DE89370400440532013000") }));

        Assert.Equal("DE89370400440532013000", Assert.Single(_store.GetTransactions(account.Id)).CounterpartyAccount);
    }

    [Fact]
    public void Datenbank_der_ersten_Version_wird_ohne_Datenverlust_erweitert()
    {
        var path = _folder.File("alt.db");
        RunSql(path, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema-v0.sql")) + """
            INSERT INTO connections VALUES (1, 's', 'Testbank', 'AT', 'session-1', '2027-06-22T10:00:00Z');
            INSERT INTO accounts VALUES (1, 'hash-1', 'uid-1', 1, 'Girokonto', NULL, 'EUR', '2026-12-24T10:00:00Z');
            INSERT INTO balances VALUES (1, 'CLAV', 'EUR', '2026-12-24T10:00:00Z', 5000, NULL);
            INSERT INTO transactions (account_id, dedupe_key, status, booking_date, amount_minor, currency, counterparty)
            VALUES (1, 'ref:R1|-1000EUR', 'BOOK', '2026-12-01', -1000, 'EUR', 'Supermarkt');
            """);

        using (var first = new BankingStore(path)) first.SavePeople([Sample.Anna, Sample.Ben]);
        using var store = new BankingStore(path); // Ein zweiter Start darf nichts mehr ändern.
        store.SavePeople([Sample.Ben, Sample.Anna]);

        var account = Assert.Single(store.GetAccounts());
        Assert.Equal(["Anna"], account.Owners);
        Assert.Equal(("app-anna", "uid-1"), (account.ApplicationId, account.Uid));
        Assert.Equal(5000, Assert.Single(store.GetLatestBalances(1)).AmountMinor);
        Assert.Equal("Supermarkt", Assert.Single(store.GetTransactions(1)).Counterparty);
        Assert.Equal(0, store.SaveFetch(1, Sample.Now, null, [], [Sample.Booked("10.00", "2026-12-01", "R1")]));
    }

    [Fact]
    public void Vor_dem_Erweitern_entsteht_eine_Sicherung()
    {
        var path = _folder.File("alt.db");
        RunSql(path, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema-v0.sql"))
            + "INSERT INTO connections VALUES (7, 's', 'Testbank', 'AT', NULL, NULL);");

        using (new BankingStore(path)) { }

        var backup = _folder.File("alt.vor-version-1.db");
        Assert.Equal(7, RunSql(backup, "SELECT id FROM connections"));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(backup));
    }

    [Fact]
    public void Neue_Datenbank_braucht_keine_Sicherung() =>
        Assert.Equal(["test.db"], Directory.GetFiles(_folder.Path).Select(Path.GetFileName));

    private static long? RunSql(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar() as long?;
    }

    [Fact]
    public void Datenbank_ist_nur_fuer_den_eigenen_Benutzer_lesbar()
    {
        if (OperatingSystem.IsWindows()) return;

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_folder.File("test.db")));
    }
}
