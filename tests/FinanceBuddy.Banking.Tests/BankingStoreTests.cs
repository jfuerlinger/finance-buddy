namespace FinanceBuddy.Banking.Tests;

public sealed class BankingStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly BankingStore _store;

    public BankingStoreTests() => _store = new BankingStore(_folder.File("test.db"));

    public void Dispose()
    {
        _store.Dispose();
        _folder.Dispose();
    }

    private StoredAccount LinkAccount(string uid = "uid-1", string sessionId = "session-1", string state = "state-1")
    {
        _store.SavePendingAuthorization(new PendingAuthorization(state, new Aspsp("Testbank", "AT")));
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
    public void Datenbank_ist_nur_fuer_den_eigenen_Benutzer_lesbar()
    {
        if (OperatingSystem.IsWindows()) return;

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_folder.File("test.db")));
    }
}
