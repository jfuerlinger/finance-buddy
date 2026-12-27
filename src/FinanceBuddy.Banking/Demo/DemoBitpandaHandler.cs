using System.Globalization;
using System.Net;
using System.Net.Http.Json;

namespace FinanceBuddy.Banking.Demo;

/// <summary>Spielt Bitpanda im selben Prozess nach, mit frei erfundenen Beständen und Kursen.</summary>
public sealed class DemoBitpandaHandler : HttpMessageHandler
{
    /// <summary>Nur eine Person des erfundenen Haushalts hat ein Depot.</summary>
    public const string Owner = "Anna";

    private const string Euro = "demo-eur";

    private static readonly (string Id, string Name, string Symbol, string? Isin, string Type, decimal Quantity, decimal Value, decimal Gain)[] Assets =
    [
        ("demo-btc", "Bitcoin", "BTC", null, "CRYPTO", 0.04215m, 3120.40m, 845.15m),
        ("demo-eth", "Ethereum", "ETH", null, "CRYPTO", 0.61m, 1540.25m, -112.30m),
        ("demo-gold", "Gold", "XAU", null, "METAL", 6.5m, 702m, 96.80m),
        ("demo-etf", "Demo Welt-ETF", "WELT", "XX0000000001", "ETF", 12.75m, 1405.05m, 210.45m),
        ("demo-sold", "Demo Verkauft", "ALT", null, "CRYPTO", 0m, 0m, 40m),
    ];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/v1/currencies" => Ok(new { data = new[] { new { id = Euro, symbol = "EUR", name = "Euro" } } }),
            "/v1/assets" => Ok(new { data = Assets.Select(a => new { id = a.Id, name = a.Name, symbol = a.Symbol, isin = a.Isin, type = a.Type }), has_next_page = false }),
            "/v1/portfolio" => Ok(new
            {
                data = Assets.Select(a => Position(a.Id, null, a.Quantity, a.Value, a.Gain)).Append(Position(null, Euro, 85.20m, 85.20m, null)),
            }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });

    private static object Position(string? asset, string? currency, decimal quantity, decimal value, decimal? gain) => new
    {
        asset_id = asset,
        currency_id = currency,
        balance = new { value = Text(quantity), asset_id = asset, currency_id = currency },
        currency_balance = new { value = Text(value), currency_id = Euro },
        total_return = gain is { } known ? new { value = Text(known), currency_id = Euro } : null,
    };

    private static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType()) };
}
