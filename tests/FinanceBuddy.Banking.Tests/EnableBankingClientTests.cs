using System.Net;
using System.Text.Json;

namespace FinanceBuddy.Banking.Tests;

public class EnableBankingClientTests
{
    [Fact]
    public async Task Freigabe_startet_mit_Bank_Rueckleitung_und_Ablaufdatum()
    {
        var http = new ScriptedHandler().Reply("""{"url":"https://bank.example/login","authorization_id":"a1","psu_id_hash":"x"}""");

        var start = await http.CreateClient().StartAuthorizationAsync(
            new Aspsp("N26", "DE"), "https://localhost:7443/callback", "state-1", Sample.Now.AddDays(180));

        Assert.Equal("https://bank.example/login", start.Url);
        var request = Assert.Single(http.Requests);
        Assert.Equal(("POST", "/auth", "Bearer test-token"), (request.Method, request.PathAndQuery, request.Authorization));
        var body = JsonDocument.Parse(request.Body!).RootElement;
        Assert.Equal("N26", body.GetProperty("aspsp").GetProperty("name").GetString());
        Assert.Equal("DE", body.GetProperty("aspsp").GetProperty("country").GetString());
        Assert.Equal("https://localhost:7443/callback", body.GetProperty("redirect_url").GetString());
        Assert.Equal("state-1", body.GetProperty("state").GetString());
        Assert.Equal("personal", body.GetProperty("psu_type").GetString());
        Assert.Equal(Sample.Now.AddDays(180), body.GetProperty("access").GetProperty("valid_until").GetDateTimeOffset());
    }

    [Fact]
    public async Task Sitzung_wird_aus_dem_Code_erzeugt()
    {
        var http = new ScriptedHandler().Reply("""
            {"session_id":"s1","aspsp":{"name":"N26","country":"DE"},"psu_type":"personal",
             "access":{"valid_until":"2027-06-22T10:00:00+00:00"},
             "accounts":[{"uid":"u1","identification_hash":"h1","identification_hashes":["h1"],"currency":"EUR",
                          "cash_account_type":"CACC","name":"Hauptkonto","account_id":{"iban":"DE89370400440532013000"}}]}
            """);

        var session = await http.CreateClient().CreateSessionAsync("code-1");

        Assert.Equal("""{"code":"code-1"}""", Assert.Single(http.Requests).Body);
        var account = Assert.Single(session.Accounts);
        Assert.Equal(("u1", "h1", "DE89370400440532013000"), (account.Uid, account.IdentificationHash, account.AccountId!.Iban));
    }

    [Fact]
    public async Task Angaben_zum_Gegenkonto_werden_gelesen()
    {
        var http = new ScriptedHandler().Reply("""
            {"transactions":[{"transaction_amount":{"currency":"EUR","amount":"1.00"},"credit_debit_indicator":"DBIT","status":"BOOK",
              "creditor_account":{"iban":null,"other":{"identification":"12345","scheme_name":"BBAN"}},
              "debtor_account":{"iban":"AT611904300234573201"},"reference_number":"RF18","merchant_category_code":"5411",
              "bank_transaction_code":{"description":null,"code":"PMNT","sub_code":"ICDT"}}]}
            """);

        var item = Assert.Single(await http.CreateClient().GetTransactionsAsync("u1", null, FetchStrategy.Longest));

        Assert.Equal("12345", item.CreditorAccount!.Other!.Identification);
        Assert.Equal("AT611904300234573201", item.DebtorAccount!.Iban);
        Assert.Equal(("PMNT", "ICDT", "RF18", "5411"),
            (item.BankTransactionCode!.Code, item.BankTransactionCode.SubCode, item.ReferenceNumber, item.MerchantCategoryCode));
    }

    [Fact]
    public async Task Umsaetze_werden_ueber_leere_Seiten_hinweg_vollstaendig_geladen()
    {
        const string item = """{"entry_reference":"R","transaction_amount":{"currency":"EUR","amount":"1.00"},"credit_debit_indicator":"DBIT","status":"BOOK","booking_date":"2026-12-01","remittance_information":["a","b"]}""";
        var http = new ScriptedHandler()
            .Reply($$"""{"transactions":[{{item}}],"continuation_key":"k 1"}""")
            .Reply("""{"transactions":[],"continuation_key":"k2"}""")
            .Reply($$"""{"transactions":[{{item}}],"continuation_key":null}""");

        var transactions = await http.CreateClient().GetTransactionsAsync("u1", new DateOnly(2026, 11, 24), FetchStrategy.Default);

        Assert.Equal(2, transactions.Count);
        Assert.Equal(
            [
                "/accounts/u1/transactions?strategy=default&date_from=2026-11-24",
                "/accounts/u1/transactions?strategy=default&date_from=2026-11-24&continuation_key=k%201",
                "/accounts/u1/transactions?strategy=default&date_from=2026-11-24&continuation_key=k2",
            ],
            http.Requests.Select(r => r.PathAndQuery));
    }

    [Fact]
    public async Task Wiederholter_Seitenschluessel_bricht_ab_statt_endlos_zu_laden()
    {
        var http = new ScriptedHandler()
            .Reply("""{"transactions":[],"continuation_key":"k"}""")
            .Reply("""{"transactions":[],"continuation_key":"k"}""");

        await Assert.ThrowsAsync<EnableBankingException>(
            () => http.CreateClient().GetTransactionsAsync("u1", null, FetchStrategy.Longest));
    }

    [Fact]
    public async Task Fehlercode_der_Bank_bleibt_erhalten()
    {
        var http = new ScriptedHandler().Reply(
            """{"code":429,"message":"Too many requests","error":"ASPSP_RATE_LIMIT_EXCEEDED"}""", HttpStatusCode.TooManyRequests);

        var error = await Assert.ThrowsAsync<EnableBankingException>(() => http.CreateClient().GetBalancesAsync("u1"));

        Assert.Equal((429, "ASPSP_RATE_LIMIT_EXCEEDED"), (error.StatusCode, error.ErrorCode));
    }

    [Fact]
    public async Task Fehler_ohne_JSON_wird_trotzdem_gemeldet()
    {
        var http = new ScriptedHandler().Reply("<html>Bad gateway</html>", HttpStatusCode.BadGateway);

        var error = await Assert.ThrowsAsync<EnableBankingException>(() => http.CreateClient().GetBalancesAsync("u1"));

        Assert.Equal((502, null), (error.StatusCode, error.ErrorCode));
    }
}
