namespace FinanceBuddy.Banking.Tests;

public sealed class AccountLinkerTests : IDisposable
{
    private const string Redirect = "https://localhost:7443/callback";
    private const string Banks = """{"aspsps":[{"name":"N26","country":"DE","maximum_consent_validity":7776000,"beta":false}]}""";
    private const string Started = """{"url":"https://bank.example/login","authorization_id":"a1"}""";

    private readonly TempFolder _folder = new();
    private readonly BankingStore _store;
    private readonly ScriptedHandler _http = new();
    private readonly AccountLinker _linker;
    private readonly List<string> _usedApplications = [];

    public AccountLinkerTests()
    {
        _store = new BankingStore(_folder.File("test.db"));
        _store.SavePeople([Sample.Anna, Sample.Ben]);
        _linker = new AccountLinker(
            applicationId => { _usedApplications.Add(applicationId); return _http.CreateClient(); }, _store, new FakeClock(Sample.Now));
    }

    public void Dispose()
    {
        _store.Dispose();
        _folder.Dispose();
    }

    private string SentState() =>
        System.Text.Json.JsonDocument.Parse(_http.Requests[1].Body!).RootElement.GetProperty("state").GetString()!;

    [Fact]
    public async Task Freigabe_nutzt_die_laengste_von_der_Bank_erlaubte_Dauer()
    {
        _http.Reply(Banks).Reply(Started);

        var url = await _linker.StartAsync("Anna", "n26", "de", Redirect);

        Assert.Equal("https://bank.example/login", url);
        var access = System.Text.Json.JsonDocument.Parse(_http.Requests[1].Body!).RootElement.GetProperty("access");
        // 90 Tage laut Bank, mit etwas Abstand zur Obergrenze.
        Assert.InRange(access.GetProperty("valid_until").GetDateTimeOffset(), Sample.Now.AddDays(89), Sample.Now.AddDays(90).AddSeconds(-1));
    }

    [Fact]
    public async Task Unbekannte_Bank_wird_mit_Hinweis_abgelehnt()
    {
        _http.Reply(Banks);

        var error = await Assert.ThrowsAsync<LinkException>(() => _linker.StartAsync("Anna", "Gibtsnicht", "DE", Redirect));

        Assert.Contains("Gibtsnicht", error.Message);
    }

    [Fact]
    public async Task Rueckleitung_verknuepft_das_Konto()
    {
        _http.Reply(Banks).Reply(Started).Reply("""
            {"session_id":"s1","aspsp":{"name":"N26","country":"DE"},"access":{"valid_until":"2027-03-24T10:00:00Z"},
             "accounts":[{"uid":"u1","identification_hash":"h1","currency":"EUR"}]}
            """);
        await _linker.StartAsync("Anna", "N26", "DE", Redirect);

        var accounts = await _linker.CompleteAsync("code-1", SentState());

        Assert.Equal("u1", Assert.Single(accounts).Uid);
    }

    [Fact]
    public async Task Freigabe_und_Einloesung_laufen_ueber_die_Anwendung_der_gewaehlten_Person()
    {
        _http.Reply(Banks).Reply(Started).Reply("""
            {"session_id":"s1","aspsp":{"name":"N26","country":"DE"},"access":{"valid_until":"2027-03-24T10:00:00Z"},
             "accounts":[{"uid":"u1","identification_hash":"h1","currency":"EUR"}]}
            """);
        await _linker.StartAsync("ben", "N26", "DE", Redirect);

        var account = Assert.Single(await _linker.CompleteAsync("code-1", SentState()));

        Assert.Equal(["app-ben"], _usedApplications.Distinct());
        Assert.Equal(["Ben"], account.Owners);
    }

    [Fact]
    public async Task Ohne_Person_wird_bei_mehreren_nachgefragt()
    {
        var error = await Assert.ThrowsAsync<LinkException>(() => _linker.StartAsync(null, "N26", "DE", Redirect));

        Assert.Contains("Anna, Ben", error.Message);
    }

    [Fact]
    public async Task Ohne_Person_reicht_die_einzige_eingerichtete()
    {
        using var store = new BankingStore(_folder.File("eine.db"));
        store.SavePeople([Sample.Anna]);
        _http.Reply(Banks).Reply(Started);

        await new AccountLinker(_ => _http.CreateClient(), store, new FakeClock(Sample.Now)).StartAsync(null, "N26", "DE", Redirect);

        Assert.Equal(2, _http.Requests.Count);
    }

    [Fact]
    public async Task Fremder_State_wird_abgelehnt_ohne_den_Code_einzuloesen()
    {
        await Assert.ThrowsAsync<LinkException>(() => _linker.CompleteAsync("code-1", "fremd"));

        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Freigabe_ohne_Konten_erklaert_den_Restricted_Mode()
    {
        _http.Reply(Banks).Reply(Started).Reply("""
            {"session_id":"s1","aspsp":{"name":"N26","country":"DE"},"access":{"valid_until":"2027-03-24T10:00:00Z"},"accounts":[]}
            """);
        await _linker.StartAsync("Anna", "N26", "DE", Redirect);

        var error = await Assert.ThrowsAsync<LinkException>(() => _linker.CompleteAsync("code-1", SentState()));

        Assert.Contains("Control Panel", error.Message);
    }
}
