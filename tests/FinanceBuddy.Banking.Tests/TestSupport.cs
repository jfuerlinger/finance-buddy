using System.Net;
using System.Text;
using FinanceBuddy.Banking;

namespace FinanceBuddy.Banking.Tests;

/// <summary>Uhr, die der Test stellt.</summary>
public sealed class FakeClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Beantwortet Anfragen der Reihe nach und merkt sich, was gesendet wurde.</summary>
public sealed class ScriptedHandler : HttpMessageHandler
{
    private readonly Queue<(HttpStatusCode Status, string Body)> _responses = new();
    public List<(string Method, string PathAndQuery, string? Authorization, string? Body)> Requests { get; } = [];

    public ScriptedHandler Reply(string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _responses.Enqueue((status, json));
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery, request.Headers.Authorization?.ToString(), body));
        var (status, json) = _responses.Dequeue();
        return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    public EnableBankingClient CreateClient() =>
        new(new HttpClient(this) { BaseAddress = new Uri("https://api.enablebanking.com") }, () => "test-token");
}

/// <summary>Leeres Verzeichnis, das nach dem Test wieder verschwindet.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("finance-buddy-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

public static class Sample
{
    public static readonly DateTimeOffset Now = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    public static readonly PersonSettings Anna = new("Anna", "app-anna");
    public static readonly PersonSettings Ben = new("Ben", "app-ben");

    public static BankSession Session(string uid = "uid-1", string sessionId = "session-1") => new(
        sessionId,
        new Aspsp("Testbank", "AT"),
        new SessionAccess(Now.AddDays(180)),
        [new BankAccount(uid, "hash-1", "EUR", "Girokonto", new AccountIdentification("AT611904300234573201"))]);

    public static Transaction Booked(
        string value, string date, string? reference = null, string direction = "DBIT", string text = "Einkauf") => new(
        new Amount("EUR", value), direction, "BOOK", reference, DateOnly.Parse(date),
        Creditor: new Party("Supermarkt"), Debtor: new Party("Max Muster"), RemittanceInformation: [text]);

    public static Transaction Pending(string value, string date) => Booked(value, date) with { Status = "PDNG" };

    public static Balance Balance(string value) => new("Verfügbar", new Amount("EUR", value), "CLAV");
}
