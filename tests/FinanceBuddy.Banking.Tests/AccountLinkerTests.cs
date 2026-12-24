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

    public AccountLinkerTests()
    {
        _store = new BankingStore(_folder.File("test.db"));
        _linker = new AccountLinker(_http.CreateClient(), _store, new FakeClock(Sample.Now));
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

        var url = await _linker.StartAsync("n26", "de", Redirect);

        Assert.Equal("https://bank.example/login", url);
        var access = System.Text.Json.JsonDocument.Parse(_http.Requests[1].Body!).RootElement.GetProperty("access");
        // 90 Tage laut Bank, mit etwas Abstand zur Obergrenze.
        Assert.InRange(access.GetProperty("valid_until").GetDateTimeOffset(), Sample.Now.AddDays(89), Sample.Now.AddDays(90).AddSeconds(-1));
    }

    [Fact]
    public async Task Unbekannte_Bank_wird_mit_Hinweis_abgelehnt()
    {
        _http.Reply(Banks);

        var error = await Assert.ThrowsAsync<LinkException>(() => _linker.StartAsync("Gibtsnicht", "DE", Redirect));

        Assert.Contains("Gibtsnicht", error.Message);
    }

    [Fact]
    public async Task Rueckleitung_verknuepft_das_Konto()
    {
        _http.Reply(Banks).Reply(Started).Reply("""
            {"session_id":"s1","aspsp":{"name":"N26","country":"DE"},"access":{"valid_until":"2027-03-24T10:00:00Z"},
             "accounts":[{"uid":"u1","identification_hash":"h1","currency":"EUR"}]}
            """);
        await _linker.StartAsync("N26", "DE", Redirect);

        var accounts = await _linker.CompleteAsync("code-1", SentState());

        Assert.Equal("u1", Assert.Single(accounts).Uid);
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
        await _linker.StartAsync("N26", "DE", Redirect);

        var error = await Assert.ThrowsAsync<LinkException>(() => _linker.CompleteAsync("code-1", SentState()));

        Assert.Contains("Control Panel", error.Message);
    }
}
