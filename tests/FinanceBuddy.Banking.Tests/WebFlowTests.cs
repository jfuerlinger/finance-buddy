using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FinanceBuddy.Banking.Tests;

/// <summary>Der ganze Weg durch den Webdienst, mit der eingebauten Demobank statt Enable Banking.</summary>
public sealed class WebFlowTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly TestDatabase _database = new();
    private readonly WebApplicationFactory<Program> _factory;

    public WebFlowTests() => _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
        .UseSetting("Storage:Folder", _folder.Path)
        .UseSetting("ConnectionStrings:financebuddy", _database.ConnectionString)
        .UseSetting("EnableBanking:UseDemoBank", "true"));

    public void Dispose()
    {
        _factory.Dispose();
        _folder.Dispose();
        _database.Dispose();
    }

    private HttpClient CreateBrowser() => _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost:7443") });

    [Fact]
    public async Task Konto_verknuepfen_abrufen_und_anzeigen()
    {
        var browser = CreateBrowser();

        // Die Demobank leitet sofort zurück, wie eine Bank nach der Freigabe.
        var linked = await browser.GetAsync("/connect?person=Anna&bank=Demobank&country=AT");
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);

        var account = (await AccountsAsync(browser))[0];
        Assert.Equal("Anna", Assert.Single(account.GetProperty("owners").EnumerateArray()).GetString());
        Assert.Equal("Demobank", account.GetProperty("bank").GetString());
        Assert.Equal("AT611904300234573201", account.GetProperty("iban").GetString());
        Assert.NotEmpty(account.GetProperty("balances").EnumerateArray());

        var id = account.GetProperty("id").GetInt64();
        var before = JsonDocument.Parse(await browser.GetStringAsync($"/accounts/{id}/transactions")).RootElement.GetArrayLength();
        Assert.True(before >= 5);
        var joint = (await AccountsAsync(browser)).Single(a => a.GetProperty("iban").GetString() == "AT009999888877776666").GetProperty("id").GetInt64();
        var rent = JsonDocument.Parse(await browser.GetStringAsync($"/accounts/{joint}/transactions")).RootElement.EnumerateArray()
            .First(t => t.GetProperty("counterparty").GetString() == "Demo Hausverwaltung");
        Assert.Equal("DE89370400440532013000", rent.GetProperty("counterpartyAccount").GetString());

        var sync = await browser.PostAsync("/sync", null);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        var after = JsonDocument.Parse(await browser.GetStringAsync($"/accounts/{id}/transactions")).RootElement.GetArrayLength();
        Assert.Equal(before, after);
    }

    private static async Task<JsonElement[]> AccountsAsync(HttpClient browser, string query = "") =>
        [.. JsonDocument.Parse(await browser.GetStringAsync("/accounts" + query)).RootElement.EnumerateArray()];

    [Fact]
    public async Task Haushalt_sieht_alle_Konten_und_das_Gemeinschaftskonto_nur_einmal()
    {
        var browser = CreateBrowser();
        await browser.GetAsync("/connect?person=Anna&bank=Demobank&country=AT");
        await browser.GetAsync("/connect?person=Ben&bank=Demobank&country=AT");

        Assert.Equal(3, (await AccountsAsync(browser)).Length);
        Assert.Equal(2, (await AccountsAsync(browser, "?person=Ben")).Length);
        Assert.Single(await AccountsAsync(browser), a => a.GetProperty("owners").GetArrayLength() == 2);
        Assert.Equal(HttpStatusCode.OK, (await browser.PostAsync("/sync", null)).StatusCode);
    }

    [Fact]
    public async Task Unbekannte_Person_wird_abgelehnt()
    {
        var response = await CreateBrowser().GetAsync("/connect?person=Fremd&bank=Demobank&country=AT");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Abgelehnte_Freigabe_wird_verstaendlich_gemeldet()
    {
        var response = await CreateBrowser().GetAsync("/callback?error=access_denied&state=x");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("access_denied", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Rueckleitung_mit_fremdem_State_wird_abgelehnt()
    {
        var response = await CreateBrowser().GetAsync("/callback?code=x&state=fremd");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Fuenfter_Abruf_am_Tag_meldet_das_Limit()
    {
        var browser = CreateBrowser();
        await browser.GetAsync("/connect?person=Anna&bank=Demobank&country=AT");
        for (var i = 0; i < 3; i++) await browser.PostAsync("/sync", null);

        var response = await browser.PostAsync("/sync", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }

    [Fact]
    public async Task Ohne_Datenbank_kommt_eine_verstaendliche_Meldung_ohne_Zugangsdaten()
    {
        using var factory = _factory.WithWebHostBuilder(host => host
            .UseSetting("ConnectionStrings:financebuddy", "Host=127.0.0.1;Port=1;Username=u;Password=streng-geheim"));

        var response = await factory.CreateClient().GetAsync("/accounts");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Datenbank", body);
        Assert.DoesNotContain("streng-geheim", body);
    }

    [Fact]
    public async Task Vorhandene_SQLite_Datei_wird_beim_Start_uebernommen()
    {
        SqliteFile.CreateV1(_folder.File("demo.db"));

        var account = Assert.Single(await AccountsAsync(CreateBrowser()));

        Assert.Equal("Testbank", account.GetProperty("bank").GetString());
    }
}
