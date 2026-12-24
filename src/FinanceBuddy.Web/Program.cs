using FinanceBuddy.Banking;
using FinanceBuddy.Banking.Demo;
using FinanceBuddy.Web;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(services => BankingSettings.From(services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(services => services.GetRequiredService<BankingSettings>().OpenStore());
builder.Services.AddSingleton(services =>
{
    var settings = services.GetRequiredService<BankingSettings>();
    var time = services.GetRequiredService<TimeProvider>();
    var http = new HttpClient(settings.UseDemoBank
        ? new DemoBankHandler(time)
        : new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
    {
        BaseAddress = new Uri("https://api.enablebanking.com"),
    };
    return new EnableBankingClient(http, settings.UseDemoBank ? () => "demo" : () => settings.CreateToken(time));
});
builder.Services.AddSingleton<AccountLinker>();
builder.Services.AddSingleton<AccountSync>();

var app = builder.Build();

app.Use(ErrorResponses.Handle);
app.MapBankingEndpoints();
app.Run();

public partial class Program;
