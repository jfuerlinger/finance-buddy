using System.Text.Json.Nodes;

namespace FinanceBuddy.Tools;

public enum Effect
{
    Read,
    Write,
    Delete,
}

/// <param name="Schema">JSON-Schema des Werts, samt Beschreibung.</param>
/// <param name="SendFileAs">Der Wert ist der Pfad einer CSV-Datei auf diesem Gerät. Gesendet wird ihr Inhalt, unter diesem Namen.</param>
public sealed record Parameter(string Name, string Schema, bool Required = false, string? SendFileAs = null);

/// <summary>Eine Funktion der API. CLI-Befehl und MCP-Werkzeug entstehen beide daraus und können sich deshalb nicht unterscheiden.</summary>
/// <param name="Name">Befehl der CLI. Das MCP-Werkzeug heißt gleich, mit Unterstrichen.</param>
/// <param name="Path">Adresse mit Platzhaltern wie {id}. Übrige Angaben kommen bei GET in die Adresse, sonst als JSON in den Inhalt.</param>
public sealed record Operation(string Name, HttpMethod Method, string Path, Effect Effect, string Description, params Parameter[] Parameters)
{
    /// <summary>Für den Server im Netz, der keine Dateien des Agenten lesen kann: Statt des Pfads kommt der Inhalt.</summary>
    public Operation WithoutLocalFiles() => this with
    {
        Parameters = [.. Parameters.Select(p => p.SendFileAs is { } field
            ? new Parameter(field, """{"type":"string","description":"Vollständiger, unveränderter Inhalt der CSV-Datei samt Kopfzeile"}""", p.Required)
            : p)],
    };

    public string ToolName => Name.Replace('-', '_');

    /// <summary>Angaben stehen als JSON im Inhalt der Anfrage.</summary>
    public bool HasBody => Method != HttpMethod.Get && Parameters.Any(p => !Path.Contains($"{{{p.Name}}}"));

    public JsonObject InputSchema => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject(Parameters.Select(p => KeyValuePair.Create(p.Name, JsonNode.Parse(p.Schema)))),
        ["required"] = new JsonArray([.. Parameters.Where(p => p.Required).Select(p => (JsonNode)p.Name)]),
        ["additionalProperties"] = false,
    };
}

public static class Operations
{
    private const string Id = """{"type":"integer","description":"Kennung aus der passenden Liste"}""";
    private const string PersonFilter = """{"type":"string","description":"Nur diese Person, ohne Angabe der ganze Haushalt"}""";
    private const string Provider = """{"type":"string","description":"Depotanbieter, immer gleich geschrieben, zum Beispiel flatex oder Trade Republic. Bitpanda wird automatisch abgerufen."}""";
    private const string Owner = """{"type":"string","description":"Person aus people, der das Depot gehört"}""";

    // Gemeinsame Felder eines Wertpapiers in Beständen und Buchungen.
    private const string SecurityFields = """
        "name":{"type":"string","description":"Bezeichnung des Wertpapiers"},
        "isin":{"type":"string","description":"ISIN. Immer angeben, wenn es eine gibt, daran wird das Wertpapier wiedererkannt."},
        "symbol":{"type":"string","description":"Kürzel, vor allem bei Kryptowerten"},
        "type":{"type":"string","enum":["STOCK","ETF","FUND","BOND","CRYPTO","CERTIFICATE","METAL","CASH","OTHER"]},
        "currency":{"type":"string","description":"Währung aller Beträge, zum Beispiel EUR"}
        """;

    private static readonly string Holdings = """
        {"type":"array","description":"Alle Positionen des Depots. Fehlende gelten als nicht mehr vorhanden.","items":{"type":"object","additionalProperties":false,
         "required":["name","quantity","currency","value"],"properties":{SECURITY_FIELDS,
          "quantity":{"type":"number","description":"Stück oder Nominale"},
          "value":{"type":"number","description":"Gesamtwert der Position, nicht der Kurs je Stück"},
          "gain":{"type":"number","description":"Gewinn oder Verlust laut Anbieter"} }}}
        """.Replace("SECURITY_FIELDS", SecurityFields);

    private static readonly string Entries = """
        {"type":"array","minItems":1,"items":{"type":"object","additionalProperties":false,
         "required":["reference","day","kind","amount","currency"],"properties":{SECURITY_FIELDS,
          "reference":{"type":"string","description":"Eindeutige Kennung beim Anbieter, etwa Beleg- oder Transaktionsnummer. Dieselbe Kennung ändert die vorhandene Buchung, statt sie zu verdoppeln."},
          "day":{"type":"string","format":"date","description":"Handels- oder Buchungstag"},
          "kind":{"type":"string","enum":["BUY","SELL","DIVIDEND","INTEREST","FEE","TAX","TRANSFER_IN","TRANSFER_OUT"],"description":"Wertpapier mit name ist Pflicht außer bei INTEREST, FEE und TAX"},
          "amount":{"type":"number","description":"Tatsächliche Zahlung nach Gebühren und Steuern. Ausgaben negativ (BUY), Eingänge positiv (SELL). Bei TRANSFER_IN und TRANSFER_OUT meist 0."},
          "quantity":{"type":"number","description":"Stück, immer positiv. Pflicht bei BUY, SELL, TRANSFER_IN und TRANSFER_OUT."},
          "price":{"type":"number","description":"Kurs je Stück"},
          "fee":{"type":"number","description":"Enthaltene Gebühren, positiv"},
          "tax":{"type":"number","description":"Enthaltene Steuern, positiv"},
          "note":{"type":"string"} }}}
        """.Replace("SECURITY_FIELDS", SecurityFields);

    public static readonly IReadOnlyList<Operation> All =
    [
        new("people", HttpMethod.Get, "/people", Effect.Read, "Personen im Haushalt auflisten."),
        new("banks", HttpMethod.Get, "/banks", Effect.Read, "Banken auflisten, die sich in einem Land verbinden lassen.",
            new Parameter("country", """{"type":"string","description":"Land, zum Beispiel AT"}""", Required: true)),
        new("connect", HttpMethod.Get, "/connect", Effect.Write,
            "Freigabe bei einer Bank starten. Liefert eine Adresse, die die Person selbst im Browser öffnen und dort bestätigen muss.",
            new Parameter("bank", """{"type":"string","description":"Name aus banks"}""", Required: true),
            new Parameter("country", """{"type":"string","description":"Land der Bank, zum Beispiel AT"}""", Required: true),
            new Parameter("person", """{"type":"string","description":"Darf bei nur einer Person fehlen"}""")),
        new("sync", HttpMethod.Post, "/sync", Effect.Write, "Alle Bankkonten und Bitpanda abrufen. Je Konto höchstens viermal in 24 Stunden."),
        new("accounts", HttpMethod.Get, "/accounts", Effect.Read, "Bankkonten mit Saldo und Ablauf der Freigabe auflisten.", new Parameter("person", PersonFilter)),
        new("transactions", HttpMethod.Get, "/accounts/{id}/transactions", Effect.Read, "Umsätze eines Bankkontos auflisten.", new Parameter("id", Id, Required: true)),
        new("portfolios", HttpMethod.Get, "/portfolios", Effect.Read, "Depots mit dem neuesten Bestand auflisten.", new Parameter("person", PersonFilter)),
        new("portfolio-entries", HttpMethod.Get, "/portfolios/{id}/entries", Effect.Read, "Buchungen eines Depots auflisten.", new Parameter("id", Id, Required: true)),
        new("save-holdings", HttpMethod.Put, "/portfolios/holdings", Effect.Write,
            "Den vollständigen Bestand eines Depots für einen Tag eintragen. Ersetzt den Bestand desselben Tages. Das Depot entsteht beim ersten Mal von selbst.",
            new Parameter("provider", Provider, Required: true),
            new Parameter("person", Owner, Required: true),
            new Parameter("day", """{"type":"string","format":"date","description":"Tag, für den der Bestand gilt"}""", Required: true),
            new Parameter("holdings", Holdings, Required: true)),
        new("save-entries", HttpMethod.Post, "/portfolios/entries", Effect.Write,
            "Buchungen wie Käufe, Verkäufe und Dividenden in ein Depot eintragen. Gespeichert wird alles oder nichts. Der Bestand ändert sich dadurch nicht, dafür gibt es save-holdings.",
            new Parameter("provider", Provider, Required: true),
            new Parameter("person", Owner, Required: true),
            new Parameter("entries", Entries, Required: true)),
        new("import-trade-republic", HttpMethod.Post, "/portfolios/import/trade-republic", Effect.Write,
            "Den Transaktionsexport (CSV) aus der App von Trade Republic übernehmen. Bekannte Buchungen werden nicht verdoppelt. Kartenzahlungen und Überweisungen werden übersprungen und gezählt.",
            new Parameter("person", Owner, Required: true),
            new Parameter("file", """{"type":"string","description":"Vollständiger Pfad der CSV-Datei auf diesem Gerät"}""", Required: true, SendFileAs: "csv"),
            new Parameter("provider", """{"type":"string","description":"Eigener Name für ein weiteres Depot, etwa ein Kinderdepot. Sonst weglassen."}""")),
        new("delete-entry", HttpMethod.Delete, "/portfolios/{id}/entries/{entryId}", Effect.Delete, "Eine Buchung endgültig löschen.",
            new Parameter("id", """{"type":"integer","description":"Kennung des Depots"}""", Required: true),
            new Parameter("entryId", """{"type":"integer","description":"Kennung der Buchung aus portfolio-entries"}""", Required: true)),
        new("delete-portfolio", HttpMethod.Delete, "/portfolios/{id}", Effect.Delete, "Ein Depot samt allen Beständen und Buchungen endgültig löschen.",
            new Parameter("id", Id, Required: true)),
    ];
}
