using System.Diagnostics;
using FinanceBuddy.Cli;
using FinanceBuddy.Tools;
using ModelContextProtocol.Server;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    var settings = new Lazy<Settings>(() => Settings.FromEnvironment(Environment.GetEnvironmentVariable));
    switch (args)
    {
        case ["login"]:
            Console.WriteLine(await settings.Value.CreateLogin().SignInAsync(OpenBrowser, stop.Token)
                ? $"Angemeldet bei {settings.Value.Address.Host}."
                : $"{settings.Value.Address.Host} verlangt keine Anmeldung.");
            return 0;

        case ["logout"]:
            Console.WriteLine(await settings.Value.CreateLogin().SignOutAsync(stop.Token) ? "Abgemeldet." : "Es gab keine Anmeldung.");
            return 0;

        case ["mcp"]:
            var options = new McpServerOptions();
            Mcp.Configure(options, settings.Value.CreateApi(), Operations.All);
            await using (var transport = new StdioServerTransport("finance-buddy"))
            await using (var server = McpServer.Create(transport, options))
                await server.RunAsync(stop.Token);
            return 0;

        default:
            return await Commands.RunAsync(args, () => settings.Value.CreateApi(), Console.In, Console.Out, Console.Error, stop.Token);
    }
}
catch (ToolException error)
{
    await Console.Error.WriteLineAsync(error.Message);
    return 1;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 130;
}

static void OpenBrowser(Uri address)
{
    Console.WriteLine($"Bitte im Browser anmelden. Öffnet er sich nicht von selbst, diese Adresse auf diesem Gerät öffnen:\n{address.AbsoluteUri}");
    try
    {
        using var browser = Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
    }
    catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
    {
        // Ohne Browser bleibt die ausgegebene Adresse.
    }
}
