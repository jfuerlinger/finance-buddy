using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FinanceBuddy.Cli;
using FinanceBuddy.Tools;
using FinanceBuddy.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace FinanceBuddy.Banking.Tests;

/// <summary>CLI und MCP-Server gegen den echten Webdienst mit der Demobank.</summary>
public sealed class CliAndMcpTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly TestDatabase _database = new();
    private readonly WebApplicationFactory<Program> _factory;

    public CliAndMcpTests() => _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
        .UseSetting("Storage:Folder", _folder.Path)
        .UseSetting("ConnectionStrings:financebuddy", _database.ConnectionString)
        .UseSetting("EnableBanking:UseDemoBank", "true")
        .ConfigureTestServices(services => services.AddSingleton<OwnApi, OwnTestApi>()));

    /// <summary>Der Testserver hat keine Adresse im Netz.</summary>
    internal sealed class OwnTestApi(IServer server) : OwnApi(server)
    {
        protected override (HttpMessageHandler Handler, Uri Address) Target { get; } = (((TestServer)server).CreateHandler(), new Uri("https://localhost:7443"));
    }

    public void Dispose()
    {
        _factory.Dispose();
        _folder.Dispose();
        _database.Dispose();
    }

    private ApiClient Api() => new(_factory.CreateClient(new() { BaseAddress = new Uri("https://localhost:7443"), AllowAutoRedirect = false }));

    private async Task<(int Code, string Output, string Errors)> RunAsync(string? input, params string[] args)
    {
        var (output, errors) = (new StringWriter(), new StringWriter());
        var code = await Commands.RunAsync(args, Api, new StringReader(input ?? ""), output, errors);
        return (code, output.ToString(), errors.ToString());
    }

    private async Task<JsonNode> ReadAsync(params string[] args)
    {
        var (code, output, errors) = await RunAsync(null, args);
        Assert.True(code == 0, errors);
        return JsonNode.Parse(output)!;
    }

    [Fact]
    public void Jede_Funktion_der_API_gibt_es_auch_in_CLI_und_MCP()
    {
        // Die Rückleitung ruft nur die Bank auf. Seiten der Oberfläche haben keine festgelegte Methode oder sind Komponenten.
        var api = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Components.Endpoints.ComponentTypeMetadata>() is null)
            .Where(e => e.Metadata.GetMetadata<System.Reflection.MethodInfo>() is not null)
            .SelectMany(e => e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
                .Select(method => $"{method} {Regex.Replace("/" + e.RoutePattern.RawText!.TrimStart('/'), ":long", "")}"))
            .Where(route => route != "GET /callback" && !route.EndsWith(" " + McpEndpoint.Path))
            .Order();

        Assert.Equal(api, Operations.All.Select(o => $"{o.Method} {o.Path}").Order());
    }

    [Fact]
    public async Task CLI_verbindet_ruft_ab_und_liest()
    {
        Assert.Equal(["Anna", "Ben"], (await ReadAsync("people")).AsArray().Select(p => p!.ToString()));
        Assert.Equal("Demobank", (await ReadAsync("banks", "--country", "AT"))[0]!["name"]!.ToString());

        // Die Adresse öffnet die Person im Browser, hier übernimmt das der Test.
        var url = (await ReadAsync("connect", "--bank", "Demobank", "--country", "AT", "--person", "Anna"))["url"]!.ToString();
        await _factory.CreateClient(new() { BaseAddress = new Uri("https://localhost:7443") }).GetAsync(url);

        var account = (await ReadAsync("accounts", "--person", "Anna"))[0]!["id"]!.ToString();
        Assert.NotEmpty((await ReadAsync("transactions", "--id", account)).AsArray());
        Assert.Contains("positions", (await ReadAsync("sync")).ToJsonString());
        Assert.Equal(5, (await ReadAsync("portfolios"))[0]!["holdings"]!.AsArray().Count);
    }

    private const string Entries = """
        {"provider":"flatex","person":"anna","entries":[
          {"reference":"A-1","day":"2026-01-05","kind":"BUY","name":"Demo AG","isin":"US0378331005","type":"STOCK","quantity":2,"price":100.5,"amount":-206.9,"fee":5.9,"currency":"EUR"},
          {"reference":"A-2","day":"2026-02-05","kind":"INTEREST","amount":1.2,"currency":"EUR"}]}
        """;

    [Fact]
    public async Task CLI_pflegt_Buchungen_und_Bestand_ein_und_loescht_sie_wieder()
    {
        var (code, output, errors) = await RunAsync(Entries, "save-entries", "--file", "-");
        Assert.True(code == 0, errors);
        Assert.Equal(2, (int)JsonNode.Parse(output)!["added"]!);
        // Andere Schreibweise, gleiche Kennungen: dasselbe Depot, nichts doppelt.
        Assert.Contains("\"updated\": 2", (await RunAsync(Entries.Replace("flatex", "Flatex"), "save-entries", "--file", "-")).Output);

        await ReadAsync("save-holdings", "--provider", "flatex", "--person", "Anna", "--day", "2026-03-01",
            "--holdings", """[{"name":"Demo AG","isin":"US0378331005","quantity":2,"currency":"EUR","value":220,"gain":13.1}]""");
        await ReadAsync("save-holdings", "--provider", "flatex", "--person", "Anna", "--day", "2026-02-01", "--holdings", "[]");

        var depot = Assert.Single((await ReadAsync("portfolios")).AsArray())!;
        Assert.Equal("2026-03-01", depot["holdingsDay"]!.ToString());
        Assert.Equal(220m, (decimal)depot["holdings"]![0]!["value"]!);

        var id = depot["id"]!.ToString();
        var entries = (await ReadAsync("portfolio-entries", "--id", id)).AsArray();
        Assert.Equal(["A-2", "A-1"], entries.Select(e => e!["reference"]!.ToString()));
        Assert.Equal(-206.9m, (decimal)entries[1]!["amount"]!);

        await ReadAsync("delete-entry", "--id", id, "--entryId", entries[0]!["id"]!.ToString());
        Assert.Single((await ReadAsync("portfolio-entries", "--id", id)).AsArray());
        await ReadAsync("delete-portfolio", "--id", id);
        Assert.Empty((await ReadAsync("portfolios")).AsArray());
        Assert.Contains("gibt es nicht", (await RunAsync(null, "delete-portfolio", "--id", id)).Errors);
    }

    [Theory]
    [InlineData("\"A-2\"", "\"A-1\"", "mehrfach")]
    [InlineData("-206.9", "206.9", "Vorzeichen")]
    [InlineData("-206.9", "-206.999", "Nachkommastellen")]
    [InlineData("US0378331005", "US0378331006", "Prüfziffer")]
    [InlineData("\"BUY\"", "\"KAUF\"", "BUY, SELL")]
    [InlineData("\"quantity\":2,", "", "quantity")]
    [InlineData("\"fee\"", "\"gebuehr\"", "gebuehr")]
    [InlineData("2026-01-05", "5.1.2026", "day")]
    [InlineData("2026-01-05", "2099-01-05", "Zukunft")]
    [InlineData("anna", "Fremd", "Anna, Ben")]
    [InlineData("flatex", "bitpanda", "automatisch")]
    public async Task Falsche_Eingaben_werden_erklaert_und_nicht_gespeichert(string from, string to, string expected)
    {
        var (code, _, errors) = await RunAsync(Entries.Replace(from, to), "save-entries", "--file", "-");

        Assert.Equal(1, code);
        Assert.Contains(expected, errors);
        Assert.Empty((await ReadAsync("portfolios")).AsArray());
    }

    [Theory]
    [InlineData(2, "gibt-es-nicht")]
    [InlineData(2, "transactions")]
    [InlineData(2, "transactions", "--konto", "1")]
    [InlineData(1, "transactions", "--id", "../people")]
    [InlineData(0, "save-entries", "--help")]
    [InlineData(0)]
    public async Task Bedienfehler_haben_einen_eigenen_Rueckgabewert(int expected, params string[] args) =>
        Assert.Equal(expected, (await RunAsync(null, args)).Code);

    [Fact]
    public void Unsichere_Adressen_werden_abgelehnt() =>
        Assert.Throws<ToolException>(() => Settings.FromEnvironment(_ => "http://finance.example"));

    [Fact]
    public async Task MCP_bietet_alle_Werkzeuge_und_pflegt_Depotdaten_ein()
    {
        var (toServer, toClient) = (new Pipe(), new Pipe());
        var options = new McpServerOptions();
        FinanceBuddy.Tools.Mcp.Configure(options, Api(), Operations.All);
        await using var server = McpServer.Create(new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()), options);
        _ = server.RunAsync();
        await using var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));

        var tools = await client.ListToolsAsync();
        Assert.Equal(Operations.All.Select(o => o.ToolName), tools.Select(t => t.Name));
        Assert.Equal(["delete_entry", "delete_portfolio"], tools.Where(t => t.ProtocolTool.Annotations!.DestructiveHint == true).Select(t => t.Name));

        var saved = await CallAsync("save_entries", JsonSerializer.Deserialize<Dictionary<string, object?>>(Entries)!);
        Assert.NotEqual(true, saved.IsError);
        Assert.Contains("Demo AG", Text(await CallAsync("portfolio_entries", new() { ["id"] = JsonNode.Parse(Text(saved))!["id"]!.GetValue<long>() })));

        var csv = _folder.File("export.csv");
        await File.WriteAllTextAsync(csv, TradeRepublicCsvTests.Csv(TradeRepublicCsvTests.Buy, TradeRepublicCsvTests.Row("c", "CASH", "CARD_TRANSACTION", amount: "-5")));
        var import = Text(await CallAsync("import_trade_republic", new() { ["person"] = "Ben", ["file"] = csv }));
        Assert.Contains("\"added\": 1", import);
        Assert.Contains("\"CARD_TRANSACTION\": 1", import);

        var wrong = await CallAsync("import_trade_republic", new() { ["person"] = "Ben", ["file"] = _folder.File("bitpanda-Anna.key") });
        Assert.True(wrong.IsError);
        Assert.Contains("keine CSV-Datei", Text(wrong));

        ValueTask<CallToolResult> CallAsync(string name, Dictionary<string, object?> arguments) => client.CallToolAsync(name, arguments);
        static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
    }

    [Fact]
    public async Task MCP_im_Netz_bietet_dieselben_Werkzeuge_liest_aber_keine_Dateien()
    {
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(
            new() { Endpoint = new Uri("https://localhost:7443" + McpEndpoint.Path), TransportMode = HttpTransportMode.StreamableHttp },
            _factory.CreateClient(new() { AllowAutoRedirect = false })));

        var tools = await client.ListToolsAsync();
        Assert.Equal(Operations.All.Select(o => o.ToolName), tools.Select(t => t.Name));
        Assert.DoesNotContain(tools, t => t.JsonSchema.GetProperty("properties").TryGetProperty("file", out _));

        var csv = TradeRepublicCsvTests.Csv(TradeRepublicCsvTests.Buy);
        var saved = await client.CallToolAsync("import_trade_republic", new Dictionary<string, object?> { ["person"] = "Ben", ["csv"] = csv });
        Assert.Contains("\"added\": 1", Assert.IsType<TextContentBlock>(Assert.Single(saved.Content)).Text);

        var path = _folder.File("export.csv");
        await File.WriteAllTextAsync(path, csv);
        var refused = await client.CallToolAsync("import_trade_republic", new Dictionary<string, object?> { ["person"] = "Ben", ["file"] = path });
        Assert.True(refused.IsError);
    }

    [Fact]
    public async Task Kinderdepot_braucht_einen_eigenen_Namen()
    {
        var csv = _folder.File("kind.csv");
        await File.WriteAllTextAsync(csv, TradeRepublicCsvTests.Csv(TradeRepublicCsvTests.Buy.Replace("DEFAULT", "JUNIOR")));

        Assert.Contains("JUNIOR", (await RunAsync(null, "import-trade-republic", "--person", "Anna", "--file", csv)).Errors);
        Assert.Equal(1, (int)(await ReadAsync("import-trade-republic", "--person", "Anna", "--file", csv, "--provider", "Kinderdepot"))["added"]!);
    }
}
