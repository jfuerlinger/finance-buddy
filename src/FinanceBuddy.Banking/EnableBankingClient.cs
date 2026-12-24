using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace FinanceBuddy.Banking;

public sealed class EnableBankingException(int statusCode, string? errorCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    /// <summary>Fehlercode der API, zum Beispiel ASPSP_RATE_LIMIT_EXCEEDED oder EXPIRED_SESSION.</summary>
    public string? ErrorCode { get; } = errorCode;
}

/// <summary>Dünner Client für die benötigten Teile der Enable-Banking-API.</summary>
public sealed class EnableBankingClient(HttpClient http, Func<string> createToken)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public async Task<IReadOnlyList<AspspInfo>> GetBanksAsync(string country, CancellationToken ct = default) =>
        (await SendAsync<AspspList>(HttpMethod.Get, $"/aspsps?country={Uri.EscapeDataString(country)}", null, ct)).Aspsps;

    public Task<AuthorizationStart> StartAuthorizationAsync(
        Aspsp bank, string redirectUrl, string state, DateTimeOffset validUntil, CancellationToken ct = default) =>
        SendAsync<AuthorizationStart>(HttpMethod.Post, "/auth", new
        {
            Access = new { ValidUntil = validUntil },
            Aspsp = bank,
            State = state,
            RedirectUrl = redirectUrl,
            PsuType = "personal",
        }, ct);

    public Task<BankSession> CreateSessionAsync(string code, CancellationToken ct = default) =>
        SendAsync<BankSession>(HttpMethod.Post, "/sessions", new { Code = code }, ct);

    public async Task<IReadOnlyList<Balance>> GetBalancesAsync(string accountUid, CancellationToken ct = default) =>
        (await SendAsync<BalanceList>(HttpMethod.Get, $"/accounts/{Uri.EscapeDataString(accountUid)}/balances", null, ct)).Balances;

    /// <summary>
    /// Lädt alle Seiten. Eine leere Seite mit continuation_key ist erlaubt, erst ein fehlender Schlüssel beendet die Liste.
    /// </summary>
    public async Task<IReadOnlyList<Transaction>> GetTransactionsAsync(
        string accountUid, DateOnly? from, FetchStrategy strategy, CancellationToken ct = default)
    {
        var path = $"/accounts/{Uri.EscapeDataString(accountUid)}/transactions?strategy={(strategy == FetchStrategy.Longest ? "longest" : "default")}";
        if (from is { } date)
            path += "&date_from=" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var all = new List<Transaction>();
        var seenKeys = new HashSet<string>();
        string? key = null;
        do
        {
            var page = await SendAsync<TransactionPage>(
                HttpMethod.Get, key is null ? path : $"{path}&continuation_key={Uri.EscapeDataString(key)}", null, ct);
            all.AddRange(page.Transactions);
            key = page.ContinuationKey;
            if (key is not null && !seenKeys.Add(key))
                throw new EnableBankingException(200, null, "Die Umsatzliste wiederholt sich, der Abruf wurde abgebrochen.");
        }
        while (key is not null);

        return all;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", createToken());
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: Json);

        using var response = await http.SendAsync(request, ct);
        var status = (int)response.StatusCode;
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            // Der Antworttext kann Kontodaten enthalten und kommt deshalb nicht in die Fehlermeldung.
            var code = ReadErrorCode(text);
            throw new EnableBankingException(status, code, $"Enable Banking antwortet mit {status}{(code is null ? "" : $" ({code})")}.");
        }

        try
        {
            return JsonSerializer.Deserialize<T>(text, Json)
                ?? throw new EnableBankingException(status, null, "Enable Banking hat eine leere Antwort geliefert.");
        }
        catch (JsonException error)
        {
            throw new EnableBankingException(status, null, $"Unerwartetes Antwortformat von Enable Banking bei {error.Path}.");
        }
    }

    private static string? ReadErrorCode(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String
                    ? error.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
