using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;

namespace FinanceBuddy.Banking.Demo;

/// <summary>
/// Spielt Enable Banking im selben Prozess nach, mit frei erfundenen Daten. So lässt sich der ganze Ablauf ohne Zugang testen.
/// Wie bei echten Banken kommen die Umsätze in Seiten, darunter auch eine leere. Jedes Konto hat rund ein Jahr Historie, damit
/// sich Auswertungen ausprobieren lassen.
/// </summary>
public sealed class DemoBankHandler(string applicationId, TimeProvider time) : HttpMessageHandler
{
    /// <summary>Erfundener Haushalt mit je einem eigenen Konto und einem gemeinsamen.</summary>
    public static readonly IReadOnlyList<PersonSettings> People = [new("Anna", "demo-anna"), new("Ben", "demo-ben")];

    private const string AnnaIban = "AT611904300234573201";
    private const string BenIban = "AT001234567890123456";
    private const string JointIban = "AT009999888877776666";

    private string OwnUid => $"{applicationId}-1";
    private string JointUid => $"{applicationId}-2";
    private DateOnly Today => DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        foreach (var uid in new[] { OwnUid, JointUid })
        {
            var booked = () => uid == JointUid ? JointBookings() : applicationId == "demo-anna" ? AnnaBookings() : BenBookings();
            if (uri.AbsolutePath == $"/accounts/{uid}/balances")
                return Balance(2400m + booked().Sum(item => item.Amount));
            if (uri.AbsolutePath == $"/accounts/{uid}/transactions")
                return Transactions([.. booked().OrderByDescending(item => item.Date)], HttpUtility.ParseQueryString(uri.Query)["continuation_key"]);
        }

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
                        ? Account(OwnUid, "demo-konto-1", "Demokonto Anna", AnnaIban)
                        : Account(OwnUid, "demo-konto-2", "Demokonto Ben", BenIban),
                    Account(JointUid, "demo-gemeinsam", "Gemeinschaftskonto", JointIban),
                },
            }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "NOT_FOUND" }) },
        };
    }

    private static object Account(string uid, string hash, string name, string iban) => new
    {
        uid, identification_hash = hash, currency = "EUR", name, account_id = new { iban },
    };

    private static HttpResponseMessage Balance(decimal amount) => Ok(new
    {
        balances = new[]
        {
            new { name = "Gebucht", balance_type = "ITBD", balance_amount = new { currency = "EUR", amount = Text(amount) } },
        },
    });

    private static async Task<string> ApproveImmediatelyAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
        return $"{body.GetProperty("redirect_url").GetString()}?code=demo&state={body.GetProperty("state").GetString()}";
    }

    private HttpResponseMessage Transactions(IReadOnlyList<Booking> booked, string? key) => key switch
    {
        null => Ok(new
        {
            transactions = booked.Take(20).Select(item => Item(item, "BOOK"))
                .Prepend(Item(new(null, Today, -8.60m, "Demo Konditorei", "Kartenzahlung"), "PDNG")),
            continuation_key = "seite-2",
        }),
        "seite-2" => Ok(new { transactions = Array.Empty<object>(), continuation_key = "seite-3" }),
        _ => Ok(new { transactions = booked.Skip(20).Select(item => Item(item, "BOOK")) }),
    };

    /// <param name="Reference">Bleibt über alle Abrufe gleich, damit nichts doppelt gespeichert wird.</param>
    private sealed record Booking(
        string? Reference, DateOnly Date, decimal Amount, string Partner, string Text, string? Iban = null, string? Code = null);

    private IEnumerable<Booking> AnnaBookings() =>
    [
        .. Monthly(28, "gehalt", 2650m, "Demo Arbeitgeber", "Gehalt"),
        .. Monthly(2, "haushalt", -1100m, "Gemeinschaftskonto", "Haushaltsbeitrag Anna", JointIban),
        .. Monthly(3, "oeffi", -49m, "Demo Verkehrsbetriebe", "Monatskarte"),
        .. Monthly(5, "handy", -19.90m, "Demo Mobilfunk", "Handytarif"),
        .. Monthly(16, "sport", -39m, "Demo Fitnessstudio", "Mitgliedschaft"),
        .. Every(9, "kleidung", 25, 95, "Demo Modehaus", "Kartenzahlung"),
        .. Every(6, "mittag", 8, 16, "Demo Gasthaus", "Kartenzahlung"),
        // Zwei gleiche Umsätze am selben Tag ohne Kennung der Bank.
        new(null, Today.AddDays(-12), -3.50m, "Demo Café", "Kaffee"),
        new(null, Today.AddDays(-12), -3.50m, "Demo Café", "Kaffee"),
    ];

    private IEnumerable<Booking> BenBookings() =>
    [
        .. Monthly(15, "gehalt", 2380m, "Demo Werkstatt", "Gehalt"),
        .. Monthly(2, "haushalt", -1100m, "Gemeinschaftskonto", "Haushaltsbeitrag Ben", JointIban),
        .. Monthly(7, "handy", -14.90m, "Demo Mobilfunk", "Handytarif"),
        .. Monthly(10, "musik", -11.99m, "Demo Streaming", "Abo"),
        .. Every(11, "tanken", 45, 78, "Demo Tankstelle", "Kartenzahlung"),
        .. Every(17, "elektronik", 30, 210, "Demo Elektromarkt", "Kartenzahlung"),
    ];

    private IEnumerable<Booking> JointBookings() =>
    [
        .. Monthly(2, "beitrag-anna", 1100m, "Anna Demo", "Haushaltsbeitrag Anna", AnnaIban),
        .. Monthly(2, "beitrag-ben", 1100m, "Ben Demo", "Haushaltsbeitrag Ben", BenIban),
        .. Monthly(4, "miete", -850m, "Demo Hausverwaltung", "Miete", "DE89370400440532013000"),
        .. Monthly(8, "strom", -96m, "Demo Energie", "Teilbetrag Strom und Gas"),
        .. Monthly(12, "internet", -34.90m, "Demo Internet", "Anschluss"),
        .. Monthly(15, "versicherung", -58.40m, "Demo Versicherung", "Haushaltsversicherung"),
        .. Every(4, "einkauf", 38, 120, "Demo Supermarkt", "Einkauf"),
        .. Every(13, "drogerie", 12, 48, "Demo Drogerie", "Einkauf"),
        .. Every(120, "urlaub", 380, 720, "Demo Reisebüro", "Urlaub"),
    ];

    private DateOnly FirstDay => Today.AddMonths(-12);

    private IEnumerable<Booking> Monthly(int day, string id, decimal amount, string partner, string text, string? iban = null) =>
        Enumerable.Range(0, 14)
            .Select(back => new DateOnly(Today.Year, Today.Month, 1).AddMonths(-back).AddDays(day - 1))
            .Where(date => date >= FirstDay && date <= Today)
            .Select(date => new Booking($"{id}-{date:yyyyMM}", date, amount, partner, text, iban, amount > 0 ? "Gutschrift" : "Lastschrift"));

    /// <summary>Unregelmäßige Beträge, die nur vom Tag abhängen und deshalb bei jedem Abruf gleich sind.</summary>
    private IEnumerable<Booking> Every(int days, string id, int from, int to, string partner, string text) =>
        Enumerable.Range(0, Today.DayNumber - FirstDay.DayNumber + 1).Select(FirstDay.AddDays)
            .Where(date => date.DayNumber % days == 0)
            .Select(date => new Booking($"{id}-{date:yyyyMMdd}", date,
                -(from * 100 + date.DayNumber * 7919L % ((to - from) * 100)) / 100m, partner, text, Code: "Kartenzahlung"));

    private static object Item(Booking item, string status)
    {
        var expense = item.Amount < 0;
        var account = item.Iban is null ? null : new { iban = item.Iban };
        return new
        {
            entry_reference = item.Reference,
            status,
            booking_date = item.Date,
            value_date = item.Date,
            credit_debit_indicator = expense ? "DBIT" : "CRDT",
            transaction_amount = new { currency = "EUR", amount = Text(Math.Abs(item.Amount)) },
            creditor = expense ? new { name = item.Partner } : null,
            debtor = expense ? null : new { name = item.Partner },
            creditor_account = expense ? account : null,
            debtor_account = expense ? null : account,
            bank_transaction_code = item.Code is null ? null : new { description = item.Code },
            remittance_information = new[] { item.Text },
        };
    }

    private static string Text(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static HttpResponseMessage Ok(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body, body.GetType()) };
}
