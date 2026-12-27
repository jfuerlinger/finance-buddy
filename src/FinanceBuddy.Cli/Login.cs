using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FinanceBuddy.Tools;

namespace FinanceBuddy.Cli;

/// <summary>
/// Anmeldung per OAuth 2 mit Authorization Code und PKCE. Alle Adressen nennt der Server selbst (RFC 9728 und RFC 8414),
/// das Programm meldet sich dort als neuer Client an (RFC 7591). Im Betrieb ist das Cloudflare Access mit „Managed OAuth“.
/// </summary>
/// <param name="http">Darf Weiterleitungen nicht selbst folgen.</param>
/// <param name="file">Datei mit den Tokens, je Adresse ein Eintrag. Nur für den angemeldeten Benutzer lesbar.</param>
public sealed partial class Login(HttpClient http, Uri address, string file, TimeProvider time)
{
    private sealed record Session(
        string ClientId, string TokenEndpoint, string? RevocationEndpoint, string Resource, string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);

    private const string Again = "Bitte „finance-buddy login“ ausführen.";
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    private readonly string _origin = address.GetLeftPart(UriPartial.Authority);

    /// <param name="openBrowser">Öffnet die Anmeldeseite.</param>
    /// <returns>false, wenn dieser Server keine Anmeldung verlangt.</returns>
    public async Task<bool> SignInAsync(Action<Uri> openBrowser, CancellationToken ct = default)
    {
        if (await DiscoverAsync(ct) is not var (resource, server))
            return false;

        using var listener = Listen(out var redirect);
        var registration = await SendAsync(new HttpRequestMessage(HttpMethod.Post, Endpoint(server, "registration_endpoint"))
        {
            Content = JsonContent.Create(new
            {
                client_name = "Finance Buddy CLI",
                redirect_uris = new[] { redirect },
                grant_types = new[] { "authorization_code", "refresh_token" },
                response_types = new[] { "code" },
                token_endpoint_auth_method = "none",
                resource,
            }),
        }, "Der Server nimmt das Programm nicht als Client an. In Cloudflare muss „Allow localhost clients“ eingeschaltet sein.", ct);
        var clientId = Text(registration, "client_id");

        var (verifier, challenge) = CreateProof();
        var state = Random();
        var authorization = Endpoint(server, "authorization_endpoint");
        openBrowser(new Uri(authorization + (authorization.Contains('?') ? "&" : "?") + Query(new()
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirect,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["state"] = state,
            ["resource"] = resource,
        })));
        var code = await WaitForCodeAsync(listener, state, ct);

        var tokenEndpoint = Endpoint(server, "token_endpoint");
        var tokens = await RequestTokensAsync(tokenEndpoint, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = clientId,
            ["redirect_uri"] = redirect,
            ["code_verifier"] = verifier,
            ["resource"] = resource,
        }, "Die Anmeldung wurde nicht bestätigt.", ct);

        using (await LockAsync(ct))
        {
            Store(ToSession(tokens, clientId, tokenEndpoint,
                server["revocation_endpoint"] is null ? null : Endpoint(server, "revocation_endpoint"), resource, previousRefreshToken: null));
        }

        return true;
    }

    /// <returns>Gültiges Zugriffstoken oder null ohne Anmeldung.</returns>
    public async Task<string?> GetTokenAsync(CancellationToken ct = default)
    {
        if (Load() is not { } session)
            return null;
        if (IsFresh(session))
            return session.AccessToken;

        // CLI und MCP-Server können gleichzeitig laufen. Ein Erneuerungstoken gilt oft nur einmal, deshalb erneuert immer nur einer.
        using (await LockAsync(ct))
        {
            session = Load();
            if (session is null || IsFresh(session))
                return session?.AccessToken;
            if (session.RefreshToken is null)
                throw new ToolException($"Die Anmeldung ist abgelaufen. {Again}");

            var tokens = await RequestTokensAsync(session.TokenEndpoint, new()
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = session.RefreshToken,
                ["client_id"] = session.ClientId,
                ["resource"] = session.Resource,
            }, $"Die Anmeldung ist abgelaufen. {Again}", ct);
            session = ToSession(tokens, session.ClientId, session.TokenEndpoint, session.RevocationEndpoint, session.Resource, session.RefreshToken);
            Store(session);
            return session.AccessToken;
        }
    }

    /// <returns>false, wenn es keine Anmeldung gab.</returns>
    public async Task<bool> SignOutAsync(CancellationToken ct = default)
    {
        using (await LockAsync(ct))
        {
            if (Load() is not { } session)
                return false;
            // Zuerst löschen: Auf diesem Gerät endet die Anmeldung auch dann, wenn der Server nicht antwortet.
            Store(null);
            if (session.RevocationEndpoint is not null)
            {
                await SendAsync(new HttpRequestMessage(HttpMethod.Post, session.RevocationEndpoint)
                {
                    Content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["token"] = session.RefreshToken ?? session.AccessToken,
                        ["client_id"] = session.ClientId,
                    }),
                }, "Auf diesem Gerät ist die Anmeldung gelöscht, der Server hat den Widerruf aber nicht bestätigt.", ct, readJson: false);
            }

            return true;
        }
    }

    private async Task<(string Resource, JsonObject Server)?> DiscoverAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await TrySendAsync(request, ct);
        if (response.IsSuccessStatusCode)
            return null;
        var hint = response.Headers.TryGetValues("WWW-Authenticate", out var values) ? MetadataAddress().Match(string.Join(", ", values)) : Match.Empty;
        if (response.StatusCode != HttpStatusCode.Unauthorized || !hint.Success)
            throw new ToolException($"{_origin} bietet keine Anmeldung per OAuth an (Status {(int)response.StatusCode}). In Cloudflare muss „Managed OAuth“ eingeschaltet sein, siehe docs/cli-und-mcp.md.");

        var metadata = Trusted(hint.Groups[1].Value);
        if (metadata.GetLeftPart(UriPartial.Authority) != _origin)
            throw new ToolException("Der Server verweist für die Anmeldung auf eine fremde Adresse.");
        var described = await SendAsync(new HttpRequestMessage(HttpMethod.Get, metadata), "Die Angaben zur Anmeldung fehlen.", ct);
        var resource = Text(described, "resource");
        // Sonst könnte ein Server Tokens für einen anderen anfordern.
        if (Trusted(resource).GetLeftPart(UriPartial.Authority) != _origin)
            throw new ToolException("Die Angaben zur Anmeldung gelten für einen anderen Server.");

        var issuer = (described["authorization_servers"] as JsonArray)?.FirstOrDefault()?.ToString() ?? throw new ToolException("Der Server nennt keine Anmeldestelle.");
        var issuerUri = Trusted(issuer);
        var server = await SendAsync(
            new HttpRequestMessage(HttpMethod.Get, issuerUri.GetLeftPart(UriPartial.Authority) + "/.well-known/oauth-authorization-server" + issuerUri.AbsolutePath.TrimEnd('/')),
            "Die Anmeldestelle beschreibt sich nicht.", ct);
        if (Text(server, "issuer").TrimEnd('/') != issuer.TrimEnd('/'))
            throw new ToolException("Die Anmeldestelle gibt sich als eine andere aus.");
        return (resource, server);
    }

    private static HttpListener Listen(out string redirect)
    {
        for (var attempt = 0; ; attempt++)
        {
            // Ein freier Port, den das System aussucht. Zwischen Aussuchen und Öffnen kann ihn ein anderes Programm nehmen.
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            try
            {
                listener.Start();
                redirect = $"http://localhost:{port}/callback";
                return listener;
            }
            catch (HttpListenerException) when (attempt < 5)
            {
            }
        }
    }

    private static async Task<string> WaitForCodeAsync(HttpListener listener, string state, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new ToolException("Die Anmeldung wurde nicht rechtzeitig abgeschlossen.");
            }

            var query = context.Request.QueryString;
            // Andere Anfragen kommen etwa vom Browser selbst oder von einer fremden Seite. Sie beenden das Warten nicht.
            if (context.Request.Url?.AbsolutePath != "/callback" || query["state"] != state)
            {
                context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                context.Response.Close();
                continue;
            }

            var code = query["code"];
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Close(Encoding.UTF8.GetBytes(
                $"<!DOCTYPE html><title>Finance Buddy</title><p>{(code is null ? "Die Anmeldung ist fehlgeschlagen." : "Du bist angemeldet.")} Dieses Fenster kannst du schließen."), willBlock: true);
            return code ?? throw new ToolException($"Die Anmeldung wurde abgelehnt ({query["error"]}).");
        }
    }

    private Task<JsonObject> RequestTokensAsync(string endpoint, Dictionary<string, string> form, string failure, CancellationToken ct) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new FormUrlEncodedContent(form) }, failure, ct);

    private Session ToSession(JsonObject tokens, string clientId, string tokenEndpoint, string? revocationEndpoint, string resource, string? previousRefreshToken) => new(
        clientId, tokenEndpoint, revocationEndpoint, resource, Text(tokens, "access_token"), tokens["refresh_token"]?.ToString() ?? previousRefreshToken,
        time.GetUtcNow().AddSeconds(double.TryParse(tokens["expires_in"]?.ToString(), out var seconds) ? seconds : 300));

    private bool IsFresh(Session session) => session.ExpiresAt > time.GetUtcNow().AddSeconds(30);

    private async Task<JsonObject> SendAsync(HttpRequestMessage request, string failure, CancellationToken ct, bool readJson = true)
    {
        using (request)
        {
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await TrySendAsync(request, ct);
            JsonObject? body = null;
            try
            {
                body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject;
            }
            catch (JsonException)
            {
            }

            if (response.StatusCode >= HttpStatusCode.InternalServerError)
                throw new ToolException($"Die Anmeldestelle ist gerade gestört (Status {(int)response.StatusCode}).");
            // Nur die Fehlerkennung, nie den ganzen Inhalt: Er könnte Tokens enthalten.
            if (!response.IsSuccessStatusCode || readJson && body is null)
                throw new ToolException($"{failure} ({body?["error"]?.ToString() ?? $"Status {(int)response.StatusCode}"})");
            return body ?? [];
        }
    }

    private async Task<HttpResponseMessage> TrySendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (HttpRequestException error)
        {
            throw new ToolException($"{request.RequestUri!.Host} ist nicht erreichbar: {error.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ToolException($"{request.RequestUri!.Host} hat nicht rechtzeitig geantwortet.");
        }
    }

    private static string Text(JsonObject source, string name) =>
        source[name]?.ToString() is { Length: > 0 } value ? value : throw new ToolException($"In der Antwort der Anmeldestelle fehlt {name}.");

    private static string Endpoint(JsonObject server, string name) => Trusted(Text(server, name)).AbsoluteUri;

    private static Uri Trusted(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && Settings.IsSafe(uri)
        ? uri
        : throw new ToolException("Der Server nennt für die Anmeldung eine unsichere Adresse.");

    private static (string Verifier, string Challenge) CreateProof()
    {
        while (true)
        {
            var verifier = Random();
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            // Cloudflare liest Werte falsch, die mit - oder _ beginnen.
            if (char.IsAsciiLetterOrDigit(challenge[0]))
                return (verifier, challenge);
        }
    }

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    private static string Query(Dictionary<string, string> values) => string.Join('&', values.Select(v => $"{v.Key}={Uri.EscapeDataString(v.Value)}"));

    private async Task<FileStream> LockAsync(CancellationToken ct)
    {
        CreateFolder();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 300)
            {
                await Task.Delay(100, ct);
            }
            catch (IOException error)
            {
                throw new ToolException($"{file} ist gesperrt: {error.Message}");
            }
        }
    }

    private Session? Load() => LoadAll().GetValueOrDefault(_origin);

    private Dictionary<string, Session> LoadAll()
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, Session>>(File.ReadAllText(file)) ?? [];
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return [];
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ToolException($"{file} lässt sich nicht lesen: {error.Message}");
        }
    }

    private void Store(Session? session)
    {
        var all = LoadAll();
        if (session is null)
            all.Remove(_origin);
        else
            all[_origin] = session;

        // Erst vollständig daneben schreiben, damit nie eine halbe Datei entsteht.
        var next = file + ".new";
        File.Delete(next);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(next, options))
            JsonSerializer.Serialize(stream, all);
        File.Move(next, file, overwrite: true);
    }

    private void CreateFolder()
    {
        var folder = Path.GetDirectoryName(file)!;
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(folder);
        else
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [GeneratedRegex("resource_metadata=\"([^\"]+)\"")]
    private static partial Regex MetadataAddress();
}

/// <summary>Hängt das Zugriffstoken an jede Anfrage und erneuert es bei Bedarf.</summary>
public sealed class LoginHandler(Login login, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (await login.GetTokenAsync(ct) is { } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, ct);
    }
}
