using System.Globalization;
using System.Text.Json;

namespace FinanceBuddy.Banking.Depots;

/// <summary>
/// Liest Bestände über die öffentliche Schnittstelle von Bitpanda. Der Client kann nur lesen, Aufträge gibt es hier nicht.
/// Beschreibung: https://docs.public.bitpanda.com/
/// </summary>
/// <param name="readKey">Liefert den API-Schlüssel, erst beim Abruf und nie für eine Meldung.</param>
public sealed class BitpandaClient(HttpClient http, Func<string> readKey)
{
    public const string Provider = "Bitpanda";
    private const string Currency = "EUR";
    private const int PageSize = 25;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    // Nur die Felder, die der Abruf braucht.
    private sealed record Position(
        Quantity Balance, string? AssetId = null, string? CurrencyId = null, Quantity? CurrencyBalance = null, Quantity? TotalReturn = null);
    private sealed record Quantity(string Value, string? CurrencyId = null);
    private sealed record Asset(string Id, string Name, string? Symbol = null, string? Isin = null, string? Type = null);
    private sealed record Fiat(string Id, string Symbol, string Name);
    private sealed record Page<T>(IReadOnlyList<T> Data, string? NextCursor = null, bool HasNextPage = false);

    public async Task<IReadOnlyList<Holding>> GetHoldingsAsync(CancellationToken ct = default)
    {
        var fiats = (await GetAsync<Page<Fiat>>("/v1/currencies", ct)).Data;
        var euro = fiats.FirstOrDefault(f => f.Symbol == Currency)?.Id
            ?? throw new DepotException(200, "Bitpanda kennt den Euro nicht mehr, der Abruf wurde abgebrochen.");

        var positions = (await GetAsync<Page<Position>>($"/v1/portfolio?equivalent_currency_id={Uri.EscapeDataString(euro)}", ct)).Data
            .Select(p => (Position: p, Quantity: Number(p.Balance)))
            .Where(p => p.Quantity != 0) // Verkaufte Positionen bleiben mit Bestand 0 in der Liste.
            .ToList();
        var assets = await GetAssetsAsync([.. positions.Select(p => p.Position.AssetId).OfType<string>().Distinct()], ct);

        return [.. positions.Select(p => new Holding(
            Describe(p.Position, assets, fiats), p.Quantity, Currency, Euros(p.Position.CurrencyBalance), Euros(p.Position.TotalReturn)))];

        long? Euros(Quantity? amount) => amount switch
        {
            null => null,
            { CurrencyId: { } other } when other != euro =>
                throw new DepotException(200, "Bitpanda nennt Werte nicht in Euro, der Abruf wurde abgebrochen."),
            _ => (long)decimal.Round(Number(amount) * 100, MidpointRounding.AwayFromZero),
        };
    }

    private static Security Describe(Position position, IReadOnlyDictionary<string, Asset> assets, IReadOnlyList<Fiat> fiats)
    {
        if (position.AssetId is { } id)
            return assets.TryGetValue(id, out var asset)
                ? new Security(id, asset.Name, NotEmpty(asset.Symbol), NotEmpty(asset.Isin), NotEmpty(asset.Type) ?? "OTHER")
                : new Security(id, "Unbekannter Wert", null, null, "OTHER");

        if (position.CurrencyId is not { } currency)
            throw new DepotException(200, "Bitpanda liefert eine Position ohne Kennung, der Abruf wurde abgebrochen.");
        var fiat = fiats.FirstOrDefault(f => f.Id == currency);
        return new Security(currency, fiat?.Name ?? "Unbekannte Währung", fiat?.Symbol, null, Security.Cash);
    }

    private async Task<Dictionary<string, Asset>> GetAssetsAsync(IReadOnlyList<string> ids, CancellationToken ct)
    {
        var assets = new Dictionary<string, Asset>();
        // Höchstens so viele Kennungen je Anfrage, wie auf eine Seite passen. So braucht es kein Blättern.
        foreach (var chunk in ids.Chunk(PageSize))
        {
            var page = await GetAsync<Page<Asset>>($"/v1/assets?page_size={PageSize}&id={string.Join(',', chunk.Select(Uri.EscapeDataString))}", ct);
            foreach (var asset in page.Data)
                assets[asset.Id] = asset;
        }

        return assets;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("x-api-key", readKey());
        using var response = await http.SendAsync(request, ct);
        var status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
            // Der Antworttext kann Kontodaten enthalten und kommt deshalb nicht in die Meldung.
            throw new DepotException(status, status switch
            {
                401 => "Bitpanda nimmt den Schlüssel nicht an. Er ist falsch oder abgelaufen. Siehe docs/bitpanda.md.",
                403 => "Dem Bitpanda-Schlüssel fehlt eine Berechtigung. Nötig sind „balance“ und „trading“. Siehe docs/bitpanda.md.",
                429 => "Bitpanda lässt gerade keine weiteren Abrufe zu. Bitte in ein paar Minuten erneut versuchen.",
                _ => $"Bitpanda antwortet mit {status}.",
            });

        try
        {
            return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(ct), Json)
                ?? throw new DepotException(status, "Bitpanda hat eine leere Antwort geliefert.");
        }
        catch (JsonException error)
        {
            throw new DepotException(status, $"Unerwartetes Antwortformat von Bitpanda bei {error.Path}.");
        }
    }

    private static decimal Number(Quantity quantity) =>
        decimal.TryParse(quantity.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new DepotException(200, "Bitpanda liefert eine Zahl in unbekannter Schreibweise, der Abruf wurde abgebrochen.");

    private static string? NotEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
