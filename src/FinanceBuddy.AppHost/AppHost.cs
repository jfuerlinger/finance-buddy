using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

// Ohne Einstellung läuft die Demobank mit erfundenen Daten. Für das echte Konto siehe docs/enable-banking.md.
var useDemoBank = builder.Configuration.GetValue("EnableBanking:UseDemoBank", true);

var web = builder.AddDotnetProject("web", "../FinanceBuddy.Web/FinanceBuddy.Web.csproj")
    .WithEnvironment("EnableBanking__UseDemoBank", useDemoBank ? "true" : "false")
    .WithHttpCommand("/sync", "Jetzt abrufen");

if (!useDemoBank)
    web.WithEnvironment("EnableBanking__ApplicationId", builder.AddParameter("enable-banking-application-id", secret: true));

builder.Build().Run();
