using System.Security.Cryptography;
using System.Text;
using FinanceBuddy.Cli;
using FinanceBuddy.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FinanceBuddy.Banking.Tests;

/// <summary>Anmeldung der CLI gegen einen nachgebauten Server, der sich verhält wie Cloudflare Access mit „Managed OAuth“.</summary>
public sealed class LoginTests : IAsyncLifetime
{
    private readonly TempFolder _folder = new();
    private readonly FakeClock _time = new(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private WebApplication _server = null!;
    private Uri _address = null!;

    // Zustand der Anmeldestelle
    private string? _challenge, _redirect, _access, _refresh, _resourceOverride;
    private int _issued, _refreshes;
    private bool _oauth = true, _deny;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        _server = builder.Build();
        _server.Urls.Add("http://127.0.0.1:0");

        _server.MapGet("/.well-known/protected", () => new { resource = _resourceOverride ?? Origin, authorization_servers = new[] { Origin } });
        _server.MapGet("/.well-known/oauth-authorization-server", () => new
        {
            issuer = Origin,
            authorization_endpoint = Origin + "/authorize",
            token_endpoint = Origin + "/token",
            registration_endpoint = Origin + "/register",
            revocation_endpoint = Origin + "/revoke",
        });
        _server.MapPost("/register", async (HttpRequest request) =>
        {
            var body = await request.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>();
            _redirect = body!["redirect_uris"]![0]!.ToString();
            return Results.Json(new { client_id = "client" }, statusCode: 201);
        });
        _server.MapGet("/authorize", (string code_challenge, string code_challenge_method, string state, string redirect_uri, string client_id, string resource) =>
        {
            Assert.Equal(("S256", _redirect, "client", Origin), (code_challenge_method, redirect_uri, client_id, resource));
            _challenge = code_challenge;
            return Results.Redirect($"{redirect_uri}?state={state}&" + (_deny ? "error=access_denied" : "code=einmal"));
        });
        _server.MapPost("/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var valid = form["grant_type"] == "refresh_token"
                ? _refresh is not null && form["refresh_token"] == _refresh
                : form["code"] == "einmal" && form["redirect_uri"] == _redirect && _challenge ==
                    System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString())));
            if (!valid)
                return Results.Json(new { error = "invalid_grant" }, statusCode: 400);
            if (form["grant_type"] == "refresh_token")
                _refreshes++;
            // Jedes Erneuerungstoken gilt nur einmal.
            (_access, _refresh) = ($"zugriff-{++_issued}", $"erneuern-{_issued}");
            return Results.Json(new { access_token = _access, refresh_token = _refresh, expires_in = 900, token_type = "bearer" });
        });
        _server.MapPost("/revoke", () => { _refresh = _access = null; });
        _server.MapFallback((HttpRequest request, HttpResponse response) =>
        {
            if (_access is not null && request.Headers.Authorization == $"Bearer {_access}")
                return Results.Json(new[] { "Anna" });
            if (!_oauth)
                return Results.Redirect("https://team.cloudflareaccess.com/login");
            response.Headers.WWWAuthenticate = $"Bearer realm=\"OAuth\", resource_metadata=\"{Origin}/.well-known/protected\"";
            return Results.Unauthorized();
        });
        await _server.StartAsync();
        _address = new Uri(_server.Urls.Single());
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _http.Dispose();
        _folder.Dispose();
    }

    private string Origin => _address.GetLeftPart(UriPartial.Authority);

    private string File => _folder.File("login.json");

    private Login CreateLogin() => new(_http, _address, File, _time);

    /// <summary>Statt des Browsers folgt der Test der Weiterleitung selbst.</summary>
    private void Browse(Uri address) => _ = Task.Run(async () =>
    {
        var target = (await _http.GetAsync(address)).Headers.Location!;
        // Eine fremde Seite, die den Port errät, kommt nicht durch.
        Assert.Equal(404, (int)(await _http.GetAsync($"{target.GetLeftPart(UriPartial.Path)}?code=fremd&state=falsch")).StatusCode);
        await _http.GetAsync(target);
    });

    private async Task<string> ReadPeopleAsync()
    {
        using var client = new HttpClient(new LoginHandler(CreateLogin(), new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })) { BaseAddress = _address };
        return await new ApiClient(client).RunAsync(Operations.All.Single(o => o.Name == "people"), []);
    }

    [Fact]
    public async Task Nach_der_Anmeldung_kommen_Daten_und_nach_der_Abmeldung_nicht_mehr()
    {
        Assert.Contains("finance-buddy login", (await Assert.ThrowsAsync<ToolException>(ReadPeopleAsync)).Message);

        Assert.True(await CreateLogin().SignInAsync(Browse));
        Assert.Contains("Anna", await ReadPeopleAsync());
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(File));

        Assert.True(await CreateLogin().SignOutAsync());
        Assert.Null(_refresh);
        Assert.False(await CreateLogin().SignOutAsync());
        await Assert.ThrowsAsync<ToolException>(ReadPeopleAsync);
    }

    [Fact]
    public async Task Abgelaufene_Tokens_erneuert_nur_einer_auch_bei_gleichzeitigen_Aufrufen()
    {
        await CreateLogin().SignInAsync(Browse);
        _time.Now += TimeSpan.FromMinutes(20);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ReadPeopleAsync()));

        Assert.All(answers, answer => Assert.Contains("Anna", answer));
        Assert.Equal(1, _refreshes);
    }

    [Fact]
    public async Task Eine_beendete_Sitzung_verlangt_eine_neue_Anmeldung()
    {
        await CreateLogin().SignInAsync(Browse);
        _time.Now += TimeSpan.FromDays(30);
        _refresh = null;

        var error = await Assert.ThrowsAsync<ToolException>(ReadPeopleAsync);
        Assert.Contains("finance-buddy login", error.Message);
        Assert.DoesNotContain("erneuern-", error.Message);
    }

    [Fact]
    public async Task Abgelehnte_Anmeldung_wird_gemeldet()
    {
        _deny = true;
        Assert.Contains("access_denied", (await Assert.ThrowsAsync<ToolException>(() => CreateLogin().SignInAsync(Browse))).Message);
        Assert.False(System.IO.File.Exists(File));
    }

    [Fact]
    public async Task Ohne_Managed_OAuth_erklaert_die_Meldung_was_fehlt()
    {
        _oauth = false;
        Assert.Contains("Managed OAuth", (await Assert.ThrowsAsync<ToolException>(() => CreateLogin().SignInAsync(Browse))).Message);
    }

    [Fact]
    public async Task Angaben_fuer_einen_fremden_Server_werden_abgelehnt()
    {
        _resourceOverride = "https://andere.example.com";
        Assert.Contains("anderen Server", (await Assert.ThrowsAsync<ToolException>(() => CreateLogin().SignInAsync(Browse))).Message);
    }
}
