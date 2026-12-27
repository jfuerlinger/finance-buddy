using System.Net;
using FinanceBuddy.Tools;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using ModelContextProtocol.AspNetCore;

namespace FinanceBuddy.Web;

/// <summary>
/// MCP-Server im Netz, für Agenten auf jedem Gerät und in der Cloud. Die Anmeldung per OAuth übernimmt Cloudflare Access,
/// hier kommt wie bei jeder anderen Anfrage nur das geprüfte Token an.
/// </summary>
public static class McpEndpoint
{
    public const string Path = "/mcp";

    // Der Server darf keine Pfade annehmen, sonst läse ein Agent Dateien auf dem Server.
    private static readonly IReadOnlyList<Operation> Remote = [.. Operations.All.Select(o => o.WithoutLocalFiles())];

    public static void AddMcpEndpoint(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<OwnApi>();
        builder.Services.AddMcpServer().WithHttpTransport(options =>
        {
            options.SessionMode = HttpServerSessionMode.Stateless;
            options.ConfigureSessionOptions = (context, server, _) =>
            {
                Mcp.Configure(server, new ApiClient(context.RequestServices.GetRequiredService<OwnApi>().ClientFor(context.Request)), Remote);
                return Task.CompletedTask;
            };
        });
    }
}

/// <summary>Ruft die eigene API auf, mit dem Token der ursprünglichen Anfrage. So gelten dieselben Prüfungen wie von außen.</summary>
public class OwnApi(IServer server)
{
    private readonly Lazy<(HttpMessageHandler Handler, Uri Address)> _target = new(() => Find(server));

    protected virtual (HttpMessageHandler Handler, Uri Address) Target => _target.Value;

    public HttpClient ClientFor(HttpRequest request)
    {
        var client = new HttpClient(Target.Handler, disposeHandler: false) { BaseAddress = Target.Address, Timeout = TimeSpan.FromMinutes(5) };
        if (request.Headers[CloudflareAccess.TokenHeader].ToString() is { Length: > 0 } token)
            client.DefaultRequestHeaders.Add(CloudflareAccess.TokenHeader, token);
        return client;
    }

    private static (HttpMessageHandler, Uri) Find(IServer server)
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        var own = addresses.Select(BindingAddress.Parse).OrderBy(a => a.Scheme == Uri.UriSchemeHttp ? 0 : 1).FirstOrDefault()
            ?? throw new SettingsException("Der Server kennt seine eigene Adresse nicht.");
        var host = own.Host is "localhost" ? "localhost" : IPAddress.TryParse(own.Host.Trim('[', ']'), out var ip) && !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any)
            ? own.Host
            : "127.0.0.1";
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        // Nur in der Entwicklung gibt es allein HTTPS. Das Zertifikat gilt für localhost, und die Verbindung verlässt das Gerät nicht.
        if (own.Scheme == Uri.UriSchemeHttps && host is "localhost" or "127.0.0.1")
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return (handler, new Uri($"{own.Scheme}://{host}:{own.Port}"));
    }
}
