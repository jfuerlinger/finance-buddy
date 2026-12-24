using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

// Ohne Einstellung läuft die Demobank mit erfundenen Daten. Für das echte Konto siehe docs/enable-banking.md.
var useDemoBank = builder.Configuration.GetValue("EnableBanking:UseDemoBank", true);

// Version vor dem Volume festlegen: Eine neue Hauptversion von Postgres kann die vorhandenen Daten nicht lesen.
var database = builder.AddPostgres("postgres")
    .WithImageTag("18.3")
    .WithDataVolume("finance-buddy-postgres")
    .AddDatabase("financebuddy");

var web = builder.AddDotnetProject("web", "../FinanceBuddy.Web/FinanceBuddy.Web.csproj")
    .WithReference(database)
    .WaitFor(database)
    .WithEnvironment("EnableBanking__UseDemoBank", useDemoBank ? "true" : "false")
    .WithHttpCommand("/sync", "Jetzt abrufen");

if (!useDemoBank)
{
    var people = builder.Configuration.GetSection("EnableBanking:People").GetChildren().ToList();
    foreach (var person in people)
    {
        var target = $"EnableBanking__People__{person.Key}__";
        web.WithEnvironment(target + "Name", person["Name"] ?? "")
            .WithEnvironment(target + "ApplicationId", builder.AddParameterFromConfiguration(
                $"application-id-{person.Key}", $"{person.Path}:ApplicationId", secret: true));
        if (person["PrivateKeyPath"] is { Length: > 0 } keyPath)
            web.WithEnvironment(target + "PrivateKeyPath", keyPath);
    }

    // Bisherige Einstellung für genau eine Person.
    if (people.Count == 0)
        web.WithEnvironment("EnableBanking__ApplicationId", builder.AddParameter("enable-banking-application-id", secret: true));
}

builder.Build().Run();
