using System.Net;
using System.Security.Cryptography;
using FinanceBuddy.Web;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace FinanceBuddy.Banking.Tests;

public sealed class CloudflareAccessTests : IDisposable
{
    private const string Team = "https://team.example.com";
    private const string Audience = "erfundene-aud";

    private readonly TempFolder _folder = new();
    private readonly TestDatabase _database = new();
    private readonly RSA _rsa = RSA.Create(2048);

    public void Dispose()
    {
        _rsa.Dispose();
        _folder.Dispose();
        _database.Dispose();
    }

    private WebApplicationFactory<Program> CreateFactory(string environment, bool configured) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment(environment)
                .UseSetting("Storage:Folder", _folder.Path)
                .UseSetting("ConnectionStrings:financebuddy", _database.ConnectionString)
                .UseSetting("EnableBanking:UseDemoBank", "true");
            if (!configured) return;

            host.UseSetting("CloudflareAccess:TeamDomain", Team).UseSetting("CloudflareAccess:Audience", Audience);
            // Schlüssel aus dem Test statt von Cloudflare.
            host.ConfigureTestServices(services => services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = Team };
                configuration.SigningKeys.Add(new RsaSecurityKey(_rsa));
                options.Configuration = configuration;
            }));
        });

    private static string Token(RSA key, string audience = Audience, string issuer = Team, int expiresInMinutes = 10) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = DateTime.UtcNow.AddHours(-2),
            Expires = DateTime.UtcNow.AddMinutes(expiresInMinutes),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(key), SecurityAlgorithms.RsaSha256),
        });

    private async Task<HttpStatusCode> GetAccountsAsync(
        string? token, string header = CloudflareAccess.TokenHeader, string path = "/accounts")
    {
        using var factory = CreateFactory("Production", configured: true);
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null) request.Headers.TryAddWithoutValidation(header, token);
        return (await factory.CreateClient().SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task Gueltiges_Token_wird_zugelassen() =>
        Assert.Equal(HttpStatusCode.OK, await GetAccountsAsync(Token(_rsa)));

    [Fact]
    public async Task Ohne_Token_gibt_es_keine_Daten() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAccountsAsync(null));

    [Theory]
    [InlineData("/")]
    [InlineData("/umsaetze")]
    [InlineData("/auswertung")]
    [InlineData("/konten/1")]
    [InlineData("/einstellungen/verbindungen")]
    [InlineData("/mcp")]
    [InlineData("/gibt-es-nicht")]
    public async Task Ohne_Token_gibt_es_keine_Seite(string path) =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAccountsAsync(null, path: path));

    [Fact]
    public async Task Mit_Token_erscheint_die_Uebersicht() =>
        Assert.Equal(HttpStatusCode.OK, await GetAccountsAsync(Token(_rsa), path: "/"));

    [Fact]
    public async Task MCP_verlangt_das_Token_und_reicht_es_an_die_API_weiter()
    {
        using var factory = CreateFactory("Production", configured: true).WithWebHostBuilder(host =>
            host.ConfigureTestServices(services => services.AddSingleton<OwnApi, CliAndMcpTests.OwnTestApi>()));

        async Task<HttpResponseMessage> CallAsync(string? token)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoint.Path)
            {
                Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"people","arguments":{}}}""", System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            if (token is not null) request.Headers.Add(CloudflareAccess.TokenHeader, token);
            return await factory.CreateClient().SendAsync(request);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(null)).StatusCode);
        Assert.Contains("Anna", await (await CallAsync(Token(_rsa))).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Token_in_anderem_Header_zaehlt_nicht() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAccountsAsync("Bearer " + Token(_rsa), "Authorization"));

    [Fact]
    public async Task Token_einer_anderen_Anwendung_wird_abgelehnt() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAccountsAsync(Token(_rsa, audience: "andere")));

    [Fact]
    public async Task Token_eines_anderen_Ausstellers_wird_abgelehnt() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAccountsAsync(Token(_rsa, issuer: "https://fremd.example.com")));

    [Fact]
    public async Task Abgelaufenes_Token_wird_abgelehnt() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAccountsAsync(Token(_rsa, expiresInMinutes: -30)));

    [Fact]
    public async Task Fremder_Schluessel_wird_abgelehnt()
    {
        using var other = RSA.Create(2048);
        Assert.Equal(HttpStatusCode.Unauthorized, await GetAccountsAsync(Token(other)));
    }

    [Fact]
    public void Ohne_Einstellung_startet_der_Betrieb_nicht()
    {
        using var factory = CreateFactory("Production", configured: false);
        Assert.Throws<SettingsException>(() => factory.CreateClient());
    }
}
