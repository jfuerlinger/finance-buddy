using System.Net;

namespace FinanceBuddy.Banking.Tests;

public sealed class AccountSyncTests : IDisposable
{
    private const string Balances = """{"balances":[{"name":"Verfügbar","balance_amount":{"currency":"EUR","amount":"100.00"},"balance_type":"CLAV"}]}""";
    private const string OneTransaction = """
        {"transactions":[{"entry_reference":"R1","transaction_amount":{"currency":"EUR","amount":"10.00"},
          "credit_debit_indicator":"DBIT","status":"BOOK","booking_date":"2026-12-20"}]}
        """;

    private readonly TempFolder _folder = new();
    private readonly BankingStore _store;
    private readonly ScriptedHandler _http = new();
    private readonly FakeClock _clock = new(Sample.Now);
    private readonly AccountSync _sync;

    public AccountSyncTests()
    {
        _store = new BankingStore(_folder.File("test.db"));
        _store.SavePeople([Sample.Anna]);
        _store.SavePendingAuthorization(new PendingAuthorization("state", new Aspsp("Testbank", "AT"), "app-anna"));
        _store.SaveSession(Sample.Session(), "state");
        _sync = new AccountSync(
            applicationId => applicationId == "app-anna" ? _http.CreateClient() : throw new InvalidOperationException(applicationId), _store, _clock);
    }

    public void Dispose()
    {
        _store.Dispose();
        _folder.Dispose();
    }

    private StoredAccount Account => Assert.Single(_store.GetAccounts());

    [Fact]
    public async Task Erster_Abruf_holt_die_laengste_Historie_und_spaetere_nur_die_letzten_30_Tage()
    {
        _http.Reply(OneTransaction).Reply(Balances).Reply(OneTransaction).Reply(Balances);

        Assert.Equal(1, (await _sync.SyncAsync(Account)).NewTransactions);
        _clock.Now = Sample.Now.AddDays(1);
        Assert.Equal(0, (await _sync.SyncAsync(Account)).NewTransactions);

        Assert.Equal("/accounts/uid-1/transactions?strategy=longest", _http.Requests[0].PathAndQuery);
        Assert.Equal("/accounts/uid-1/transactions?strategy=default&date_from=2026-11-24", _http.Requests[2].PathAndQuery);
        Assert.Equal(10000, Assert.Single(_store.GetLatestBalances(Account.Id)).AmountMinor);
    }

    [Fact]
    public async Task Nach_erneuter_Freigabe_kommt_wieder_die_laengste_Historie()
    {
        _http.Reply(OneTransaction).Reply(Balances).Reply(OneTransaction).Reply(Balances);
        await _sync.SyncAsync(Account);

        await _sync.SyncAsync(Account, afterAuthorization: true);

        Assert.Equal("/accounts/uid-1/transactions?strategy=longest", _http.Requests[2].PathAndQuery);
    }

    [Fact]
    public async Task Fuenfter_Abruf_in_24_Stunden_wird_lokal_gestoppt()
    {
        for (var i = 0; i < 4; i++)
        {
            _http.Reply(OneTransaction).Reply(Balances);
            await _sync.SyncAsync(Account);
        }

        await Assert.ThrowsAsync<DailyLimitException>(() => _sync.SyncAsync(Account));
        Assert.Equal(8, _http.Requests.Count);

        _clock.Now = Sample.Now.AddHours(25);
        _http.Reply(OneTransaction).Reply(Balances);
        await _sync.SyncAsync(Account);
    }

    [Fact]
    public async Task Fehlgeschlagener_Abruf_zaehlt_mit_und_speichert_nichts()
    {
        _http.Reply(OneTransaction).Reply("""{"error":"ASPSP_ERROR"}""", HttpStatusCode.BadRequest);

        await Assert.ThrowsAsync<EnableBankingException>(() => _sync.SyncAsync(Account));

        Assert.Empty(_store.GetTransactions(Account.Id));
        Assert.Equal(1, _store.CountFetchAttemptsSince(Account.Id, Sample.Now.AddHours(-24)));
    }

    [Fact]
    public async Task Nicht_verfuegbarer_Zeitraum_faellt_auf_die_laengste_Historie_zurueck()
    {
        _http.Reply(OneTransaction).Reply(Balances);
        await _sync.SyncAsync(Account);
        _clock.Now = Sample.Now.AddDays(120);
        _http.Reply("""{"error":"WRONG_TRANSACTIONS_PERIOD"}""", HttpStatusCode.UnprocessableEntity).Reply(OneTransaction).Reply(Balances);

        await _sync.SyncAsync(Account);

        Assert.Equal("/accounts/uid-1/transactions?strategy=longest&date_from=2026-11-24", _http.Requests[3].PathAndQuery);
    }
}
