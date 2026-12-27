using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FinanceBuddy.Banking.Tests;

/// <summary>Die Seiten, wie ein Browser sie bekommt, mit den Daten der Demobank.</summary>
public sealed class WebPageTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly TestDatabase _database = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _browser;

    public WebPageTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
            .UseSetting("Storage:Folder", _folder.Path)
            .UseSetting("ConnectionStrings:financebuddy", _database.ConnectionString)
            .UseSetting("EnableBanking:UseDemoBank", "true"));
        _browser = _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost:7443") });
        _browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");
    }

    public void Dispose()
    {
        _factory.Dispose();
        _folder.Dispose();
        _database.Dispose();
    }

    private Task<HttpResponseMessage> ConnectAsync(string person) =>
        _browser.GetAsync($"/connect?person={person}&bank=Demobank&country=AT");

    private async Task<string> ReadAsync(string path) => WebUtility.HtmlDecode(await _browser.GetStringAsync(path));

    [Theory]
    [InlineData("/")]
    [InlineData("/umsaetze")]
    [InlineData("/auswertung")]
    [InlineData("/depots")]
    [InlineData("/einstellungen/verbindungen")]
    [InlineData("/einstellungen/kategorien")]
    [InlineData("/einstellungen/darstellung")]
    public async Task Jede_Seite_erscheint_auch_ohne_Konto(string path) =>
        Assert.Contains("<h1", await ReadAsync(path));

    [Fact]
    public async Task Ein_Fehler_mitten_in_der_Seite_wird_erklaert()
    {
        using var factory = _factory.WithWebHostBuilder(host => host.UseSetting("ConnectionStrings:financebuddy", ""));
        using var browser = factory.CreateClient();
        browser.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        var response = await browser.GetAsync("/depots");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("ConnectionStrings:financebuddy fehlt", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Nach_der_Freigabe_geht_es_zu_den_Verbindungen()
    {
        var response = await ConnectAsync("Anna");

        Assert.Equal("/einstellungen/verbindungen?verbunden=ja", response.RequestMessage!.RequestUri!.PathAndQuery);
        Assert.Contains("Demokonto Anna", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Umsaetze_lassen_sich_durchsuchen()
    {
        await ConnectAsync("Anna");

        var page = await ReadAsync("/umsaetze?q=cafe");

        Assert.Contains("2 Umsätze", page);
        Assert.Contains("−7,00\u00a0€ · 2 Umsätze", page);
        Assert.Contains("Demo Café", page);
        Assert.DoesNotContain("Demo Supermarkt", page);
    }

    [Fact]
    public async Task Gewaehlte_Gegenseite_filtert_die_Umsaetze_und_die_Liste_bleibt_vollstaendig()
    {
        await ConnectAsync("Anna");

        var page = await ReadAsync("/umsaetze?partner=demo%20café");

        Assert.Contains("umsatz=", page);
        Assert.Equal(2, page.Split("entry__open").Length - 1);
        Assert.Contains(">Demo Supermarkt<", page);
        Assert.Equal(1, page.Split("class=\"sf-item\"").Count(part => part.Split('>')[0].Contains("aria-current=\"true\"")));
    }

    [Fact]
    public async Task Ohne_Wahl_erscheint_die_Seite_hell() =>
        Assert.Contains("data-theme=\"light\"", await ReadAsync("/"));

    [Fact]
    public async Task Person_schraenkt_die_Konten_ein()
    {
        await ConnectAsync("Anna");
        await ConnectAsync("Ben");

        var page = await ReadAsync("/?person=Ben");

        Assert.Contains("Demokonto Ben", page);
        Assert.Contains("Gemeinschaftskonto", page);
        Assert.DoesNotContain("Demokonto Anna", page);
    }

    [Fact]
    public async Task Auswertung_nennt_die_Gegenseiten()
    {
        await ConnectAsync("Anna");

        Assert.Contains("Demo Hausverwaltung", await ReadAsync("/auswertung"));
    }

    [Theory]
    [InlineData("/umsaetze?von=heute&bis=99&ab=x&max=-1&konto=abc&art=fremd&sort=x&anzahl=-5&umsatz=999&zeitraum=nie&person=Fremd&waehrung=XXX")]
    [InlineData("/umsaetze?kategorie=xyz")]
    [InlineData("/einstellungen/kategorien?id=xyz")]
    [InlineData("/auswertung?nach=xyz")]
    [InlineData("/auswertung?monate=-3&konto=abc&art=fremd")]
    [InlineData("/auswertung?monate=999999999")]
    public async Task Unsinnige_Angaben_in_der_Adresse_stoeren_nicht(string path)
    {
        await ConnectAsync("Anna");

        Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Text_der_Suche_wird_nicht_als_HTML_ausgegeben() =>
        Assert.DoesNotContain("<script>alert", await _browser.GetStringAsync("/umsaetze?q=<script>alert(1)</script>"));

    private Task<HttpResponseMessage> PostAsync(string path, params (string Name, string Value)[] fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(fields.Select(f => KeyValuePair.Create(f.Name, f.Value))),
        };
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        return _browser.SendAsync(request);
    }

    [Fact]
    public async Task Kategorie_am_Umsatz_waehlen_ordnet_die_aehnlichen_zu()
    {
        await ConnectAsync("Anna");
        var list = await ReadAsync("/umsaetze?q=supermarkt&zeitraum=alles");
        var id = Regex.Match(list, @"umsatz=(\d+)").Groups[1].Value;
        var category = Regex.Match(list, @"value=""(\d+)""[^>]*>Lebensmittel<").Groups[1].Value;

        var page = WebUtility.HtmlDecode(await (await PostAsync(
            $"/umsaetze?q=supermarkt&umsatz={id}", ("_handler", "kategorie"), ("CategoryId", category))).Content.ReadAsStringAsync());

        Assert.Matches(@"Selbst gewählt, gilt auch für \d+ ähnliche Umsätze\.", page);
        Assert.Contains("automatisch", page);
        Assert.Contains("0 Umsätze", await ReadAsync("/umsaetze?q=supermarkt&zeitraum=alles&kategorie=ohne"));
        Assert.Contains("0 Umsätze", await ReadAsync($"/umsaetze?q=drogerie&zeitraum=alles&kategorie={category}"));
        Assert.Contains($"kategorie={category}", await ReadAsync("/auswertung?nach=kategorie"));
    }

    [Fact]
    public async Task Kategorien_lassen_sich_anlegen_umbenennen_und_loeschen()
    {
        const string page = "/einstellungen/kategorien";
        Assert.Contains(">Garten<", await ReadPostAsync(page, ("_handler", "anlegen"), ("Name", " Garten ")));
        Assert.Contains("gibt es schon", await ReadPostAsync(page, ("_handler", "anlegen"), ("Name", "garten")));
        Assert.Contains("darf nicht leer", await ReadPostAsync(page, ("_handler", "anlegen"), ("Name", " ")));

        var id = Regex.Match(await ReadAsync(page), @"id=(\d+)"">Garten<").Groups[1].Value;
        Assert.Contains(">Balkon<", await ReadPostAsync($"{page}?id={id}", ("_handler", "bearbeiten"), ("Action", "umbenennen"), ("Name", "Balkon")));
        Assert.DoesNotContain(">Balkon<", await ReadPostAsync($"{page}?id={id}", ("_handler", "bearbeiten"), ("Action", "loeschen"), ("Name", "Balkon")));

        async Task<string> ReadPostAsync(string path, params (string, string)[] fields) =>
            WebUtility.HtmlDecode(await (await PostAsync(path, fields)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Depots_lassen_sich_ohne_Bankkonto_abrufen()
    {
        Assert.Contains("Noch kein Depot", await ReadAsync("/depots"));

        var result = WebUtility.HtmlDecode(await (await PostAsync("/einstellungen/verbindungen", ("_handler", "abrufen"))).Content.ReadAsStringAsync());

        Assert.Contains("Bitpanda Anna: 5 Positionen.", result);
        var page = await ReadAsync("/depots");
        Assert.Contains("6852,90\u00a0€", page);
        Assert.Contains("0,04215", page);
        Assert.Contains("Kryptowert · BTC", page);
        Assert.DoesNotContain("Demo Verkauft", page);
        Assert.Contains("Noch kein Depot", await ReadAsync("/depots?person=Ben"));
    }

    [Fact]
    public async Task CSV_von_Trade_Republic_laesst_sich_hochladen()
    {
        var csv = TradeRepublicCsvTests.Csv(TradeRepublicCsvTests.Buy, TradeRepublicCsvTests.Row("c", "CASH", "CARD_TRANSACTION", amount: "-5"));

        Assert.Contains("1 neue Buchung, 0 schon bekannt. Nicht übernommen, weil keine Depotbuchung: 1 × CARD_TRANSACTION.", await UploadAsync(csv));
        Assert.Contains("0 neue Buchungen, 1 schon bekannt.", await UploadAsync(csv));
        Assert.Contains("kein Transaktionsexport", await UploadAsync("a,b\n1,2"));
        var page = await ReadAsync("/depots");
        Assert.Contains("Demo AG", page);
        Assert.Contains("−123,55\u00a0€", page);

        async Task<string> UploadAsync(string content)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/einstellungen/verbindungen")
            {
                Content = new MultipartFormDataContent
                {
                    { new StringContent("traderepublic"), "_handler" }, { new StringContent("Anna"), "ImportPerson" },
                    { new StringContent("Trade Republic"), "ImportName" }, { new StringContent(content), "ImportFile", "export.csv" },
                },
            };
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
            return WebUtility.HtmlDecode(await (await _browser.SendAsync(request)).Content.ReadAsStringAsync());
        }
    }

    [Theory]
    [InlineData("/gibt-es-nicht")]
    [InlineData("/konten/9")]
    public async Task Unbekannte_Adresse_ergibt_eine_Seite_mit_404(string path)
    {
        var response = await _browser.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("<h1", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Abgelehnte_Freigabe_ergibt_im_Browser_eine_Seite()
    {
        var response = await _browser.GetAsync("/callback?error=access_denied&state=x");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("access_denied", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("same-origin", HttpStatusCode.OK)]
    [InlineData("cross-site", HttpStatusCode.BadRequest)]
    public async Task Formulare_nimmt_nur_die_eigene_Seite_an(string site, HttpStatusCode expected)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/einstellungen/darstellung")
        {
            Content = new FormUrlEncodedContent([new("_handler", "darstellung"), new("Theme", "dark")]),
        };
        request.Headers.Add("Sec-Fetch-Site", site);

        Assert.Equal(expected, (await _browser.SendAsync(request)).StatusCode);
    }
}
