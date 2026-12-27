using System.Collections.Concurrent;
using FinanceBuddy.Banking;
using FinanceBuddy.Banking.Demo;
using FinanceBuddy.Banking.Depots;
using FinanceBuddy.Web;
using FinanceBuddy.Web.Components;

var builder = WebApplication.CreateBuilder(args);

builder.AddCloudflareAccess();
// Sonst stünde die Rückleitung der Bank samt code und state im Protokoll.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services => BankingSettings.From(services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(services => services.GetRequiredService<BankingSettings>()
    .OpenStore(services.GetRequiredService<ILogger<BankingStore>>()));
// Jede Person hat eine eigene Anwendung bei Enable Banking, daher ein Client je Application ID.
builder.Services.AddSingleton<Func<string, EnableBankingClient>>(services =>
{
    var settings = services.GetRequiredService<BankingSettings>();
    var time = services.GetRequiredService<TimeProvider>();
    var clients = new ConcurrentDictionary<string, EnableBankingClient>();
    return applicationId => clients.GetOrAdd(applicationId, id =>
    {
        var http = new HttpClient(settings.UseDemoBank
            ? new DemoBankHandler(id, time)
            : new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            BaseAddress = new Uri("https://api.enablebanking.com"),
        };
        return new EnableBankingClient(http, settings.UseDemoBank ? () => "demo" : () => settings.CreateToken(id, time));
    });
});
builder.Services.AddSingleton<AccountLinker>();
builder.Services.AddSingleton<AccountSync>();
builder.Services.AddSingleton<Func<string, BitpandaClient>>(services =>
{
    var settings = services.GetRequiredService<BankingSettings>();
    // Der Schlüssel gehört zur Anfrage, nicht zur Verbindung. Deshalb genügt ein HttpClient für alle Personen.
    var http = new HttpClient(settings.UseDemoBank
        ? new DemoBitpandaHandler()
        : new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://api.public.bitpanda.com"),
    };
    return person => new BitpandaClient(http, settings.UseDemoBank ? () => "demo" : () => settings.ReadBitpandaKey(person));
});
builder.Services.AddSingleton<DepotSync>();
builder.Services.AddSingleton<DepotImport>();
builder.Services.AddSingleton<HouseholdSync>();
builder.AddMcpEndpoint();
builder.Services.AddScoped<PageState>();
// Unlesbare Eingaben beantwortet überall ErrorResponses, nicht nur in der Entwicklung.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
// Die Seiten entstehen vollständig am Server, ohne dauerhafte Verbindung zum Browser.
builder.Services.AddRazorComponents();

var app = builder.Build();

app.Use(ErrorResponses.Handle);
app.UseStatusCodePagesWithReExecute("/nicht-gefunden");
app.MapStaticAssets();
app.MapBankingEndpoints();
app.MapDepotEndpoints();
app.MapMcp(McpEndpoint.Path);
app.MapRazorComponents<App>();
app.Run();

public partial class Program;
