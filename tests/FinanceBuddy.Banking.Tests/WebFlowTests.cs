using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FinanceBuddy.Banking.Tests;

/// <summary>Der ganze Weg durch den Webdienst, mit der eingebauten Demobank statt Enable Banking.</summary>
public sealed class WebFlowTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly WebApplicationFactory<Program> _factory;

    public WebFlowTests() => _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
        .UseSetting("Storage:Folder", _folder.Path)
        .UseSetting("EnableBanking:UseDemoBank", "true"));

    public void Dispose()
    {
        _factory.Dispose();
        _folder.Dispose();
    }

    private HttpClient CreateBrowser() => _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost:7443") });

    [Fact]
    public async Task Konto_verknuepfen_abrufen_und_anzeigen()
    {
        var browser = CreateBrowser();

        // Die Demobank leitet sofort zurück, wie eine Bank nach der Freigabe.
        var linked = await browser.GetAsync("/connect?bank=Demobank&country=AT");
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);

        var account = Assert.Single(JsonDocument.Parse(await browser.GetStringAsync("/accounts")).RootElement.EnumerateArray());
        Assert.Equal("Demobank", account.GetProperty("bank").GetString());
        Assert.Equal("AT611904300234573201", account.GetProperty("iban").GetString());
        Assert.NotEmpty(account.GetProperty("balances").EnumerateArray());

        var id = account.GetProperty("id").GetInt64();
        var before = JsonDocument.Parse(await browser.GetStringAsync($"/accounts/{id}/transactions")).RootElement.GetArrayLength();
        Assert.True(before >= 5);
        var rent = JsonDocument.Parse(await browser.GetStringAsync($"/accounts/{id}/transactions")).RootElement.EnumerateArray()
            .Single(t => t.GetProperty("counterparty").GetString() == "Demo Hausverwaltung");
        Assert.Equal("DE89370400440532013000", rent.GetProperty("counterpartyAccount").GetString());

        var sync = await browser.PostAsync("/sync", null);
        Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        var after = JsonDocument.Parse(await browser.GetStringAsync($"/accounts/{id}/transactions")).RootElement.GetArrayLength();
        Assert.Equal(before, after);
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
        await browser.GetAsync("/connect?bank=Demobank&country=AT");
        for (var i = 0; i < 3; i++) await browser.PostAsync("/sync", null);

        var response = await browser.PostAsync("/sync", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }
}
