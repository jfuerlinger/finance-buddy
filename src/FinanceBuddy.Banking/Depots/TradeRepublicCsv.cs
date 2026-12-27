using System.Globalization;
using Microsoft.VisualBasic.FileIO;

namespace FinanceBuddy.Banking.Depots;

/// <param name="Skipped">Nicht übernommene Zeilen je Art, vor allem Kartenzahlungen und Überweisungen.</param>
/// <param name="AccountTypes">Kontoarten in der Datei, etwa DEFAULT oder JUNIOR für ein Kinderdepot.</param>
public sealed record TradeRepublicExport(
    IReadOnlyList<DepotEntry> Entries, IReadOnlyDictionary<string, int> Skipped, IReadOnlyList<string> AccountTypes);

/// <summary>
/// Liest den Transaktionsexport aus der App von Trade Republic. Das Format ist nicht dokumentiert, Vorlage sind die Beispiele in
/// https://github.com/portfolio-performance/portfolio (Ordner datatransfer/traderepublic).
/// </summary>
public static class TradeRepublicCsv
{
    private static readonly string[] Needed =
        ["date", "account_type", "category", "type", "asset_class", "name", "symbol", "shares", "price", "amount", "fee", "tax", "currency", "transaction_id"];

    public static TradeRepublicExport Read(string csv)
    {
        csv = csv.TrimStart('\uFEFF');
        // Ältere Exporte trennen mit Strichpunkt, neuere mit Komma.
        var header = csv.Split('\n', 2)[0];
        using var parser = new TextFieldParser(new StringReader(csv))
        {
            Delimiters = [header.Contains(';') ? ";" : ","],
            HasFieldsEnclosedInQuotes = true,
        };

        var entries = new Dictionary<string, DepotEntry>();
        var skipped = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var accounts = new SortedSet<string>(StringComparer.Ordinal);
        try
        {
            var columns = (parser.ReadFields() ?? []).Select((name, index) => (name, index)).ToDictionary(c => c.name, c => c.index);
            if (Needed.Where(name => !columns.ContainsKey(name)).ToList() is { Count: > 0 } missing)
                throw new InputException($"Das ist kein Transaktionsexport von Trade Republic, es fehlen die Spalten {string.Join(", ", missing)}.");

            while (!parser.EndOfData)
            {
                var line = parser.LineNumber;
                var fields = parser.ReadFields()!;
                if (fields.Length != columns.Count)
                    throw new InputException($"Zeile {line} hat {fields.Length} statt {columns.Count} Spalten. Die Datei wurde vielleicht verändert.");
                var row = new Row(name => fields[columns[name]], line);
                accounts.Add(row.Text("account_type") ?? "DEFAULT");

                if (KindOf(row) is not { } kind)
                {
                    var type = row.Text("type") ?? "?";
                    skipped[type] = skipped.GetValueOrDefault(type) + 1;
                    continue;
                }

                var entry = EntryOf(row, kind);
                if (!entries.TryAdd(entry.Reference, entry) && entries[entry.Reference] != entry)
                    throw new InputException($"Zeile {line}: Die transaction_id {entry.Reference} kommt mit verschiedenem Inhalt mehrfach vor.");
            }
        }
        catch (MalformedLineException error)
        {
            throw new InputException($"Zeile {error.LineNumber} ist kein gültiges CSV.");
        }

        return new TradeRepublicExport([.. entries.Values], skipped, [.. accounts]);
    }

    /// <returns>Art der Depotbuchung oder null für Zahlungen, die nur das Verrechnungskonto betreffen.</returns>
    private static string? KindOf(Row row)
    {
        var hasSecurity = row.Text("symbol") is not null;
        return (row.Text("category"), row.Text("type")) switch
        {
            ("TRADING", "BUY") or ("CASH", "PRIVATE_MARKET_BUY") => "BUY",
            ("TRADING", "SELL") or ("CASH", "PRIVATE_MARKET_SELL" or "FINAL_MATURITY" or "TILG" or "EARLY_REDEMPTION") => "SELL",
            // Ein unbekanntes Geschäft zu überspringen, würde den Bestand verfälschen.
            ("TRADING", var type) => throw new InputException($"Zeile {row.Line}: Die Handelsart {type} ist noch nicht bekannt."),
            ("CASH", "DIVIDEND" or "DISTRIBUTION" or "DIVIDEND_EQUIVALENT_PAYMENT") => "DIVIDEND",
            ("CASH", "INTEREST_PAYMENT") => "INTEREST",
            ("CASH", "EARNINGS") => Net(row) > 0 ? "DIVIDEND" : "TAX",
            ("CASH", "TAX" or "TAX_OPTIMIZATION" or "PRE_DETERMINED_TAX_BASE" or "SEC_ACCOUNT") => Net(row) == 0 ? null : "TAX",
            // Aktiensplits, Umtausch und Depotübertrag ändern nur die Stückzahl.
            ("CORPORATE_ACTION" or "DELIVERY", _) when hasSecurity && row.Number("shares") is { } shares and not 0 =>
                shares > 0 ? "TRANSFER_IN" : "TRANSFER_OUT",
            _ => null,
        };
    }

    private static DepotEntry EntryOf(Row row, string kind)
    {
        var symbol = row.Text("symbol")?.ToUpperInvariant();
        var isin = symbol is not null && DepotImport.IsIsin(symbol) ? symbol : null;
        if (kind is "BUY" or "SELL" or "TRANSFER_IN" or "TRANSFER_OUT" && (symbol is null || row.Number("shares") is null or 0))
            throw new InputException($"Zeile {row.Line}: Wertpapier oder Stückzahl fehlt.");

        return new DepotEntry(
            row.Text("transaction_id") ?? throw new InputException($"Zeile {row.Line}: transaction_id fehlt."),
            DateOnly.TryParseExact(row.Text("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? day
                : throw new InputException($"Zeile {row.Line}: Das Datum ist unlesbar."),
            kind,
            symbol is null ? null : new Security(symbol, row.Text("name") ?? symbol, isin is null ? symbol : null, isin, TypeOf(row.Text("asset_class"))),
            row.Number("shares") is { } shares ? Math.Abs(shares) : null,
            row.Number("price"),
            row.Text("currency") ?? throw new InputException($"Zeile {row.Line}: Die Währung fehlt."),
            Minor(Net(row), row),
            // Trade Republic führt Gebühren und Steuern als negative Beträge, eine Erstattung positiv.
            row.Number("fee") is { } fee ? Minor(-fee, row) : null,
            row.Number("tax") is { } tax ? Minor(-tax, row) : null,
            row.Text("description"));
    }

    /// <summary>In amount sind Gebühren und Steuern noch nicht berücksichtigt.</summary>
    private static decimal Net(Row row) => (row.Number("amount") ?? 0) + (row.Number("fee") ?? 0) + (row.Number("tax") ?? 0);

    private static long Minor(decimal amount, Row row) => Math.Abs(amount) < 1_000_000_000_000m
        ? Money.ToMinorUnits(new Amount(row.Text("currency") ?? "EUR",
            decimal.Round(amount, Money.DecimalsOf(row.Text("currency") ?? "EUR"), MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture)))
        : throw new InputException($"Zeile {row.Line}: Der Betrag ist zu groß.");

    private static string TypeOf(string? assetClass) => assetClass switch
    {
        "STOCK" or "BOND" or "CRYPTO" or "FUND" => assetClass,
        "PRIVATE_FUND" => "FUND",
        "DERIVATIVE" => "CERTIFICATE",
        _ => "OTHER",
    };

    private sealed record Row(Func<string, string> Field, long Line)
    {
        public string? Text(string column) => Field(column).Trim() is { Length: > 0 } text ? text : null;

        public decimal? Number(string column) => Text(column) is not { } text
            ? null
            : decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new InputException($"Zeile {Line}: {column} ist keine Zahl. Die Datei wurde vielleicht in einer Tabellenkalkulation gespeichert.");
    }
}
