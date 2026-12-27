using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FinanceBuddy.Cli;

/// <summary>Erwartbarer Fehler, die Meldung ist für Menschen und Agenten gedacht.</summary>
public sealed class CliException(string message) : Exception(message);

/// <summary>Führt eine Funktion über die API aus. CLI und MCP-Server verwenden beide nur diesen Weg.</summary>
/// <param name="http">Darf Weiterleitungen nicht selbst folgen, sonst ginge die Adresse der Bank verloren.</param>
public sealed class ApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static ApiClient FromEnvironment(Func<string, string?> read)
    {
        var address = read("FINANCE_BUDDY_URL") is { Length: > 0 } url ? url : "https://localhost:7443";
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            throw new CliException("FINANCE_BUDDY_URL muss mit https:// beginnen.");

        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { BaseAddress = uri, Timeout = TimeSpan.FromMinutes(5) };
        var (id, secret) = (read("FINANCE_BUDDY_ACCESS_CLIENT_ID"), read("FINANCE_BUDDY_ACCESS_CLIENT_SECRET"));
        if (string.IsNullOrEmpty(id) != string.IsNullOrEmpty(secret))
            throw new CliException("FINANCE_BUDDY_ACCESS_CLIENT_ID und FINANCE_BUDDY_ACCESS_CLIENT_SECRET gehören zusammen, eines davon fehlt.");
        if (!string.IsNullOrEmpty(id))
        {
            http.DefaultRequestHeaders.Add("CF-Access-Client-Id", id);
            http.DefaultRequestHeaders.Add("CF-Access-Client-Secret", secret);
        }

        return new ApiClient(http);
    }

    /// <returns>Antwort der API als lesbares JSON.</returns>
    public async Task<string> RunAsync(Operation operation, JsonObject arguments, CancellationToken ct = default)
    {
        using var request = await CreateRequestAsync(operation, arguments, ct);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw new CliException($"Finance Buddy ist unter {http.BaseAddress} nicht erreichbar: {error.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CliException("Finance Buddy hat nicht rechtzeitig geantwortet.");
        }

        using (response)
        {
            var target = response.Headers.Location;
            if (target is { IsAbsoluteUri: true } && target.Host.EndsWith(".cloudflareaccess.com", StringComparison.OrdinalIgnoreCase)
                || response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new CliException("Cloudflare Access lässt die Anfrage nicht durch. Dienst-Token und Richtlinie prüfen, siehe docs/cli-und-mcp.md.");
            if (operation.Name == "connect" && target is not null)
                return new JsonObject { ["url"] = target.ToString() }.ToJsonString(Readable);

            var body = Parse(await response.Content.ReadAsStringAsync(ct));
            if (body is null)
                throw new CliException($"Unter {http.BaseAddress} antwortet kein passender Finance Buddy (Status {(int)response.StatusCode}).");
            if (!response.IsSuccessStatusCode)
                throw new CliException((body as JsonObject)?["error"]?.ToString() ?? body.ToJsonString(Readable));
            return body.ToJsonString(Readable);
        }
    }

    private static async Task<HttpRequestMessage> CreateRequestAsync(Operation operation, JsonObject arguments, CancellationToken ct)
    {
        if (arguments.FirstOrDefault(a => operation.Parameters.All(p => p.Name != a.Key)) is { Key: { } unknown })
            throw new CliException($"{operation.Name} kennt die Angabe {unknown} nicht.");
        if (operation.Parameters.FirstOrDefault(p => p.Required && arguments[p.Name] is null) is { } missing)
            throw new CliException($"Für {operation.Name} fehlt die Angabe {missing.Name}.");

        var path = operation.Path;
        var rest = new JsonObject();
        foreach (var (name, value) in arguments.Where(a => a.Value is not null))
        {
            var placeholder = $"{{{name}}}";
            if (operation.Parameters.Single(p => p.Name == name).SendFileAs is { } field)
                rest[field] = await ReadCsvAsync(value!.ToString(), ct);
            else if (!path.Contains(placeholder))
                rest[name] = value!.DeepClone();
            else if (long.TryParse(value!.ToString(), out var id)) // Alle Platzhalter sind Kennungen.
                path = path.Replace(placeholder, id.ToString());
            else
                throw new CliException($"{name} muss eine ganze Zahl sein.");
        }

        if (operation.Method == HttpMethod.Get && rest.Count > 0)
            path += "?" + string.Join('&', rest.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!.ToString())}"));
        var request = new HttpRequestMessage(operation.Method, path);
        request.Headers.Accept.ParseAdd("application/json");
        if (operation.HasBody)
            request.Content = new StringContent(rest.ToJsonString(), Encoding.UTF8, "application/json");
        return request;
    }

    private static async Task<string> ReadCsvAsync(string path, CancellationToken ct)
    {
        // Ein Agent soll hier nicht versehentlich andere Dateien wie Schlüssel übertragen.
        if (!path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            throw new CliException($"{path} ist keine CSV-Datei.");
        try
        {
            return await File.ReadAllTextAsync(path, ct);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"{path} lässt sich nicht lesen: {error.Message}");
        }
    }

    private static JsonNode? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
