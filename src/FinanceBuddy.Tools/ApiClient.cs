using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FinanceBuddy.Tools;

/// <summary>Erwartbarer Fehler, die Meldung ist für Menschen und Agenten gedacht.</summary>
public sealed class ToolException(string message) : Exception(message);

/// <summary>Führt eine Funktion über die API aus. CLI und beide MCP-Server verwenden nur diesen Weg.</summary>
/// <param name="http">Darf Weiterleitungen nicht selbst folgen, sonst ginge die Adresse der Bank verloren.</param>
public sealed class ApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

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
            throw new ToolException($"Finance Buddy ist unter {http.BaseAddress} nicht erreichbar: {error.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ToolException("Finance Buddy hat nicht rechtzeitig geantwortet.");
        }

        using (response)
        {
            var target = response.Headers.Location;
            if (target is { IsAbsoluteUri: true } && target.Host.EndsWith(".cloudflareaccess.com", StringComparison.OrdinalIgnoreCase)
                || response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new ToolException("Die Anfrage ist nicht angemeldet. Bitte „finance-buddy login“ ausführen, siehe docs/cli-und-mcp.md.");
            if (operation.Name == "connect" && target is not null)
                return new JsonObject { ["url"] = target.ToString() }.ToJsonString(Readable);

            var body = Parse(await response.Content.ReadAsStringAsync(ct));
            if (body is null)
                throw new ToolException($"Unter {http.BaseAddress} antwortet kein passender Finance Buddy (Status {(int)response.StatusCode}).");
            if (!response.IsSuccessStatusCode)
                throw new ToolException((body as JsonObject)?["error"]?.ToString() ?? body.ToJsonString(Readable));
            return body.ToJsonString(Readable);
        }
    }

    private static async Task<HttpRequestMessage> CreateRequestAsync(Operation operation, JsonObject arguments, CancellationToken ct)
    {
        if (arguments.FirstOrDefault(a => operation.Parameters.All(p => p.Name != a.Key)) is { Key: { } unknown })
            throw new ToolException($"{operation.Name} kennt die Angabe {unknown} nicht.");
        if (operation.Parameters.FirstOrDefault(p => p.Required && arguments[p.Name] is null) is { } missing)
            throw new ToolException($"Für {operation.Name} fehlt die Angabe {missing.Name}.");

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
                throw new ToolException($"{name} muss eine ganze Zahl sein.");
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
            throw new ToolException($"{path} ist keine CSV-Datei.");
        try
        {
            return await File.ReadAllTextAsync(path, ct);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"{path} lässt sich nicht lesen: {error.Message}");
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
