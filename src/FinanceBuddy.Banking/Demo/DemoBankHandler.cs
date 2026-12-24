using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;

namespace FinanceBuddy.Banking.Demo;

/// <summary>
/// Spielt Enable Banking im selben Prozess nach, mit frei erfundenen Daten. So lässt sich der ganze Ablauf ohne Zugang testen.
/// Wie bei echten Banken kommen die Umsätze in Seiten, darunter auch eine leere.
/// </summary>
public sealed class DemoBankHandler(string applicationId, TimeProvider time) : HttpMessageHandler
{
    /// <summary>Erfundener Haushalt mit je einem eigenen Konto und einem gemeinsamen.</summary>
    public static readonly IReadOnlyList<PersonSettings> People = [new("Anna", "demo-anna"), new("Ben", "demo-ben")];

    private string OwnUid => $"{applicationId}-1";
    private string JointUid => $"{applicationId}-2";

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (new[] { OwnUid, JointUid }.Any(uid => uri.AbsolutePath == $"/accounts/{uid}/balances"))
            return Balances();
        if (new[] { OwnUid, JointUid }.Any(uid => uri.AbsolutePath == $"/accounts/{uid}/transactions"))
            return Transactions(HttpUtility.ParseQueryString(uri.Query)["continuation_key"]);

        return (request.Method.Method, uri.AbsolutePath) switch
        {
            ("GET", "/aspsps") => Ok(new
            {
                aspsps = new[] { new { name = "Demobank", country = "AT", maximum_consent_validity = 180 * 24 * 3600, beta = false } },
            }),
            ("POST", "/auth") => Ok(new { url = await ApproveImmediatelyAsync(request, ct) }),
            ("POST", "/sessions") => Ok(new
            {
                session_id = Guid.NewGuid(),
                aspsp = new { name = "Demobank", country = "AT" },
                access = new { valid_until = time.GetUtcNow().AddDays(180) },
                accounts = new[]
                {
                    applicationId == "demo-anna"
                        ? Account(OwnUid, "demo-konto-1", "Demokonto", "AT611904300234573201")
                        : Account(OwnUid, "demo-konto-2", "Demokonto", "AT001234567890123456"),
                    Account(JointUid, "demo-gemeinsam", "Gemeinschaftskonto", "AT009999888877776666"),
                },
            }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "NOT_FOUND" }) },
        };
    }

    private static object Account(string uid, string hash, string name, string iban) => new
    {
        uid, identification_hash = hash, currency = "EUR", name, account_id = new { iban },
    };

    private static HttpResponseMessage Balances() => Ok(new
    {
        balances = new[]
        {
            new { name = "Verfügbar", balance_type = "CLAV", balance_amount = new { currency = "EUR", amount = "2314.58" } },
        },
    });

    private static async Task<string> ApproveImmediatelyAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
        return $"{body.GetProperty("redirect_url").GetString()}?code=demo&state={body.GetProperty("state").GetString()}";
    }

    private HttpResponseMessage Transactions(string? key) => key switch
    {
        null => Ok(new
        {
            transactions = new[]
            {
                Item(null, "PDNG", 0, "DBIT", "12.90", "Demo Gasthaus", "Kartenzahlung"),
                Item("D-6", "BOOK", 1, "DBIT", "64.37", "Demo Supermarkt", "Einkauf"),
                Item("D-5", "BOOK", 3, "DBIT", "49.00", "Demo Verkehrsbetriebe", "Monatskarte"),
            },
            continuation_key = "seite-2",
        }),
        "seite-2" => Ok(new { transactions = Array.Empty<object>(), continuation_key = "seite-3" }),
        _ => Ok(new
        {
            transactions = new[]
            {
                Item("D-4", "BOOK", 9, "DBIT", "850.00", "Demo Hausverwaltung", "Miete", "DE89370400440532013000"),
                Item(null, "BOOK", 12, "DBIT", "3.50", "Demo Café", "Kaffee"),
                Item(null, "BOOK", 12, "DBIT", "3.50", "Demo Café", "Kaffee"),
                Item("D-1", "BOOK", 24, "CRDT", "2500.00", "Demo Arbeitgeber", "Gehalt"),
            },
        }),
    };

    private object Item(string? reference, string status, int daysAgo, string direction, string amount, string partner, string text, string? iban = null)
    {
        var date = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-daysAgo);
        return new
        {
            entry_reference = reference,
            status,
            booking_date = date,
            value_date = date,
            credit_debit_indicator = direction,
            transaction_amount = new { currency = "EUR", amount },
            creditor = direction == "DBIT" ? new { name = partner } : null,
            debtor = direction == "CRDT" ? new { name = partner } : null,
            creditor_account = iban is null ? null : new { iban },
            remittance_information = new[] { text },
        };
    }

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType()) };
}
