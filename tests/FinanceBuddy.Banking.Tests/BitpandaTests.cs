using System.Net;
using FinanceBuddy.Banking.Depots;
using FinanceBuddy.Web;
using Microsoft.Extensions.Configuration;

namespace FinanceBuddy.Banking.Tests;

public class BitpandaTests
{
    private const string Currencies = """{"data":[{"id":"eur","symbol":"EUR","name":"Euro"},{"id":"usd","symbol":"USD","name":"US-Dollar"}]}""";

    private static BitpandaClient Client(HttpMessageHandler http) =>
        new(new HttpClient(http) { BaseAddress = new Uri("https://api.public.bitpanda.com") }, () => "geheimer-schluessel");

    private static string Portfolio(params string[] positions) => $$"""{"data":[{{string.Join(',', positions)}}]}""";

    private static string Position(string asset, string balance, string value, string valueCurrency = "eur") => $$"""
        {"asset_id":"{{asset}}","currency_id":null,"balance":{"value":"{{balance}}","asset_id":"{{asset}}"},"unbekanntes_feld":1,
         "currency_balance":{"value":"{{value}}","currency_id":"{{valueCurrency}}"},"total_return":{"value":"-1.005","currency_id":"eur"} }
        """;

    [Fact]
    public async Task Bestaende_kommen_mit_Namen_Wert_und_Gewinn()
    {
        var http = new ScriptedHandler().Reply(Currencies)
            .Reply(Portfolio(
                Position("btc", "0.123456789012345678", "1234.565"),
                """{"currency_id":"eur","balance":{"value":"20.5"},"currency_balance":{"value":"20.5","currency_id":"eur"}}""",
                Position("alt", "0", "0")))
            .Reply("""{"data":[{"id":"btc","name":"Bitcoin","symbol":"BTC","isin":"","type":"CRYPTO"}],"has_next_page":false}""");

        var holdings = await Client(http).GetHoldingsAsync();

        Assert.Equal(
        [
            new Holding(new Security("btc", "Bitcoin", "BTC", null, "CRYPTO"), 0.123456789012345678m, "EUR", 123457, -101),
            new Holding(new Security("eur", "Euro", "EUR", null, Security.Cash), 20.5m, "EUR", 2050, null),
        ], holdings);
        Assert.Equal(["/v1/currencies", "/v1/portfolio?equivalent_currency_id=eur", "/v1/assets?page_size=25&id=btc"], http.Requests.Select(r => r.PathAndQuery));
        Assert.All(http.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task Viele_Werte_werden_in_mehreren_Anfragen_benannt()
    {
        var ids = Enumerable.Range(0, 30).Select(i => $"a{i}").ToArray();
        string Page(IEnumerable<string> part) => $$"""{"data":[{{string.Join(',', part.Select(id => $$"""{"id":"{{id}}","name":"Wert {{id}}"}"""))}}]}""";
        var http = new ScriptedHandler().Reply(Currencies).Reply(Portfolio([.. ids.Select(id => Position(id, "1", "1"))]))
            .Reply(Page(ids[..25])).Reply(Page(ids[25..]));

        var holdings = await Client(http).GetHoldingsAsync();

        Assert.Equal(ids.Select(id => $"Wert {id}"), holdings.Select(h => h.Security.Name));
    }

    [Theory]
    [InlineData("1", "1", "usd")]
    [InlineData("viel", "1", "eur")]
    [InlineData("1", "1,5", "eur")]
    public async Task Unklare_Werte_brechen_den_Abruf_ab(string balance, string value, string currency)
    {
        var http = new ScriptedHandler().Reply(Currencies).Reply(Portfolio(Position("btc", balance, value, currency))).Reply("""{"data":[]}""");

        await Assert.ThrowsAsync<DepotException>(() => Client(http).GetHoldingsAsync());
    }

    [Fact]
    public async Task Fehlende_Liste_gilt_nicht_als_leeres_Depot()
    {
        var http = new ScriptedHandler().Reply(Currencies).Reply("{}");

        await Assert.ThrowsAsync<DepotException>(() => Client(http).GetHoldingsAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "abgelaufen")]
    [InlineData(HttpStatusCode.Forbidden, "Berechtigung")]
    [InlineData(HttpStatusCode.TooManyRequests, "erneut")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task Fehler_nennen_weder_Schluessel_noch_Antworttext(HttpStatusCode status, string expected)
    {
        var http = new ScriptedHandler().Reply("""{"detail":"vertraulich"}""", status);

        var error = await Assert.ThrowsAsync<DepotException>(() => Client(http).GetHoldingsAsync());

        Assert.Equal((int)status, error.StatusCode);
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("vertraulich", error.Message);
        Assert.DoesNotContain("geheimer-schluessel", error.Message);
    }

    [Fact]
    public async Task Schluessel_steht_im_vorgesehenen_Header()
    {
        var http = new HeaderHandler();

        await Assert.ThrowsAsync<DepotException>(() => Client(http).GetHoldingsAsync());

        Assert.Equal("geheimer-schluessel", http.Key);
    }

    private sealed class HeaderHandler : HttpMessageHandler
    {
        public string? Key { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Key = request.Headers.GetValues("x-api-key").Single();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }
    }

    private static Holding Holding(string id, long value) => new(new Security(id, id, null, null, "CRYPTO"), 1.000000000000000001m, "EUR", value, null);

    [Fact]
    public void Letzter_Stand_ersetzt_den_vom_selben_Tag_und_ein_leeres_Depot_bleibt_leer()
    {
        using var database = new TestDatabase();
        using var store = database.OpenStore();
        store.SavePeople([Sample.Anna, Sample.Ben]);
        var day = new DateOnly(2026, 12, 24);

        store.SaveHoldings("Bitpanda", "Anna", Sample.Now, day, [Holding("btc", 100), Holding("eth", 300)]);
        store.SaveHoldings("Bitpanda", "Ben", Sample.Now, day, [Holding("btc", 50)]);
        store.SaveHoldings("Bitpanda", "Anna", Sample.Now.AddHours(1), day, [Holding("btc", 110), Holding("gold", 200)]);

        var anna = store.GetDepots()[0];
        Assert.Equal(("Anna", Sample.Now.AddHours(1)), (anna.Owner, anna.LastSyncedAt));
        Assert.Equal([Holding("gold", 200), Holding("btc", 110)], anna.Holdings);
        Assert.Single(store.GetDepots()[1].Holdings);

        store.SaveHoldings("Bitpanda", "Anna", Sample.Now.AddDays(1), day.AddDays(1), []);
        Assert.Empty(store.GetDepots()[0].Holdings);
    }

    [Fact]
    public void Eingerichtet_ist_wer_eine_Schluesseldatei_hat()
    {
        using var folder = new TempFolder();
        var settings = BankingSettings.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Folder"] = folder.Path,
            ["ConnectionStrings:financebuddy"] = "Host=db",
            ["EnableBanking:People:0:Name"] = "Anna",
            ["EnableBanking:People:0:ApplicationId"] = "app-anna",
            ["EnableBanking:People:1:Name"] = "Ben",
            ["EnableBanking:People:1:ApplicationId"] = "app-ben",
        }).Build());

        Assert.Empty(settings.BitpandaOwners);
        File.WriteAllText(folder.File("bitpanda-Anna.key"), "abc\n");
        File.WriteAllText(folder.File("bitpanda-Ben.key"), "abc\ndef");

        Assert.Equal(["Anna", "Ben"], settings.BitpandaOwners);
        Assert.Equal("abc", settings.ReadBitpandaKey("Anna"));
        Assert.DoesNotContain("def", Assert.Throws<SettingsException>(() => settings.ReadBitpandaKey("Ben")).Message);
    }
}
