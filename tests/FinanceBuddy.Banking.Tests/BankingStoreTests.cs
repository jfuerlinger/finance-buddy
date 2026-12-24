namespace FinanceBuddy.Banking.Tests;

public sealed class BankingStoreTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly BankingStore _store;

    public BankingStoreTests()
    {
        _store = _database.OpenStore();
        _store.SavePeople([Sample.Anna, Sample.Ben]);
    }

    public void Dispose()
    {
        _store.Dispose();
        _database.Dispose();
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
    public void Zweiter_Start_behaelt_die_Daten()
    {
        var account = LinkAccount();
        Save(account, null, Sample.Booked("10.00", "2026-12-01", "R1"));

        using var again = _database.OpenStore();

        Assert.Single(again.GetTransactions(account.Id));
    }

    [Fact]
    public void Verschiedene_Schemas_sind_getrennt()
    {
        LinkAccount();

        using var other = _database.OpenStore("anderes");

        Assert.Empty(other.GetPeople());
        Assert.Empty(other.GetAccounts());
    }

    [Fact]
    public async Task Zwei_gleichzeitige_Starts_legen_das_Schema_nur_einmal_an()
    {
        var stores = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => _database.OpenStore("neu"))));

        foreach (var store in stores)
        {
            Assert.Empty(store.GetAccounts());
            store.Dispose();
        }
    }

    [Fact]
    public void Zeitpunkte_mit_Zeitzone_bleiben_derselbe_Zeitpunkt()
    {
        var account = LinkAccount();
        var vienna = new DateTimeOffset(2026, 12, 24, 11, 0, 0, TimeSpan.FromHours(1));

        _store.RecordFetchAttempt(account.Id, vienna);

        Assert.Equal(1, _store.CountFetchAttemptsSince(account.Id, Sample.Now));
        Assert.Equal(0, _store.CountFetchAttemptsSince(account.Id, Sample.Now.AddSeconds(1)));
    }
}
