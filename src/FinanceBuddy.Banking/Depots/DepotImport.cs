using System.Text.Json.Serialization;

namespace FinanceBuddy.Banking.Depots;

/// <summary>Eine Eingabe ist unvollständig oder widersprüchlich. Die Meldung sagt, was zu berichtigen ist.</summary>
public sealed class InputException(string message, bool notFound = false) : Exception(message)
{
    public bool NotFound { get; } = notFound;
}

// Unbekannte Felder sind ein Fehler. Sonst ginge ein falsch geschriebenes Feld unbemerkt verloren.

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HoldingInput(
    string? Name, decimal? Quantity, string? Currency, decimal? Value, decimal? Gain = null, string? Isin = null, string? Symbol = null, string? Type = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record HoldingsInput(string? Provider, string? Person, DateOnly? Day, IReadOnlyList<HoldingInput>? Holdings);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EntryInput(
    string? Reference, DateOnly? Day, string? Kind, decimal? Amount, string? Currency, string? Name = null, string? Isin = null,
    string? Symbol = null, string? Type = null, decimal? Quantity = null, decimal? Price = null, decimal? Fee = null, decimal? Tax = null,
    string? Note = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EntriesInput(string? Provider, string? Person, IReadOnlyList<EntryInput>? Entries);

/// <param name="Provider">Name des Depots, nur für ein zweites Depot derselben Person nötig, etwa ein Kinderdepot.</param>
/// <param name="Csv">Inhalt der Exportdatei.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TradeRepublicInput(string? Person, string? Csv, string? Provider = null);

public sealed record TradeRepublicResult(long DepotId, int Added, int Updated, IReadOnlyDictionary<string, int> Skipped);

/// <summary>Prüft von außen eingepflegte Bestände und Buchungen und speichert sie.</summary>
public sealed class DepotImport(BankingStore store, TimeProvider time)
{
    public static readonly IReadOnlyList<string> SecurityTypes = ["STOCK", "ETF", "FUND", "BOND", "CRYPTO", "CERTIFICATE", "METAL", "CASH", "OTHER"];

    public static readonly IReadOnlyList<string> EntryKinds =
        ["BUY", "SELL", "DIVIDEND", "INTEREST", "FEE", "TAX", "TRANSFER_IN", "TRANSFER_OUT"];

    public (long DepotId, int Positions) SaveHoldings(HoldingsInput input)
    {
        var (provider, person) = Target(input.Provider, input.Person);
        var day = Day(input.Day, "day");
        var holdings = (input.Holdings ?? throw new InputException("holdings fehlt. Ein leeres Depot braucht eine leere Liste."))
            .Select((item, index) =>
            {
                var at = $"holdings[{index}]";
                if (item is null)
                    throw new InputException($"{at} ist leer.");
                var currency = Currency(item.Currency, at);
                return new Holding(
                    SecurityOf(item.Name, item.Isin, item.Symbol, item.Type, at),
                    item.Quantity ?? throw new InputException($"{at}.quantity fehlt."),
                    currency,
                    Minor(item.Value ?? throw new InputException($"{at}.value fehlt, der Gesamtwert der Position."), currency, $"{at}.value"),
                    item.Gain is { } gain ? Minor(gain, currency, $"{at}.gain") : null);
            }).ToList();

        if (holdings.GroupBy(h => h.Security.ProviderId).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InputException($"{twice.Key} steht mehrfach in holdings. Bitte zu einer Position zusammenfassen.");
        return (store.SaveHoldings(provider, person, time.GetUtcNow(), day, holdings), holdings.Count);
    }

    public (long DepotId, int Added, int Updated) SaveEntries(EntriesInput input)
    {
        var (provider, person) = Target(input.Provider, input.Person);
        var entries = (input.Entries is { Count: > 0 } list ? list : throw new InputException("entries fehlt oder ist leer.")).Select(EntryOf).ToList();
        if (entries.GroupBy(e => e.Reference).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InputException($"Die reference {twice.Key} steht mehrfach in entries. Jede Buchung braucht eine eigene.");
        return store.SaveDepotEntries(provider, person, time.GetUtcNow(), entries);
    }

    /// <summary>Übernimmt einen Export von Trade Republic. Zeiträume dürfen sich überschneiden, bekannte Buchungen bleiben einmalig.</summary>
    public TradeRepublicResult ImportTradeRepublic(TradeRepublicInput input)
    {
        const string usual = "Trade Republic";
        var (provider, person) = Target(Text(input.Provider) ?? usual, input.Person);
        var export = TradeRepublicCsv.Read(Text(input.Csv) ?? throw new InputException("Die CSV-Datei fehlt oder ist leer."));
        if (export.AccountTypes.Count > 1)
            throw new InputException($"Die Datei enthält mehrere Konten ({string.Join(", ", export.AccountTypes)}). Bitte je Konto eine eigene Datei exportieren.");
        if (export.AccountTypes is [not "DEFAULT"] && string.Equals(provider, usual, StringComparison.OrdinalIgnoreCase))
            throw new InputException($"Die Datei gehört zu einem eigenen Konto ({export.AccountTypes[0]}). Bitte einen eigenen Namen für das Depot angeben, etwa „Trade Republic Kinderdepot“.");
        if (export.Entries.Count == 0)
            throw new InputException("In der Datei stehen keine Depotbuchungen.");

        var (id, added, updated) = store.SaveDepotEntries(provider, person, time.GetUtcNow(), export.Entries);
        return new TradeRepublicResult(id, added, updated, export.Skipped);
    }

    private DepotEntry EntryOf(EntryInput item, int index)
    {
        var at = $"entries[{index}]";
        if (item is null)
            throw new InputException($"{at} ist leer.");
        var reference = Text(item.Reference) ?? throw new InputException(
            $"{at}.reference fehlt, die Kennung beim Anbieter, etwa Beleg- oder Transaktionsnummer.");
        var kind = Choice(item.Kind, EntryKinds, $"{at}.kind");
        var currency = Currency(item.Currency, at);
        var amount = Minor(item.Amount ?? throw new InputException($"{at}.amount fehlt."), currency, $"{at}.amount");
        var needsSecurity = kind is "BUY" or "SELL" or "DIVIDEND" or "TRANSFER_IN" or "TRANSFER_OUT";
        var hasSecurity = Text(item.Name) is not null || Text(item.Isin) is not null || Text(item.Symbol) is not null;

        if (kind == "BUY" && amount > 0 || kind == "SELL" && amount < 0)
            throw new InputException($"{at}.amount hat das falsche Vorzeichen. Käufe sind negativ, Verkäufe positiv.");
        if (kind is "BUY" or "SELL" or "TRANSFER_IN" or "TRANSFER_OUT" && item.Quantity is not > 0)
            throw new InputException($"{at}.quantity fehlt oder ist nicht größer als 0. Die Richtung steht in kind.");

        return new DepotEntry(
            reference, Day(item.Day, $"{at}.day"), kind,
            needsSecurity || hasSecurity ? SecurityOf(item.Name, item.Isin, item.Symbol, item.Type, at) : null,
            item.Quantity, item.Price, currency, amount,
            item.Fee is { } fee ? Minor(fee, currency, $"{at}.fee") : null,
            item.Tax is { } tax ? Minor(tax, currency, $"{at}.tax") : null,
            Text(item.Note));
    }

    private (string Provider, string Person) Target(string? provider, string? person)
    {
        var name = Text(provider) ?? throw new InputException("provider fehlt, zum Beispiel flatex.");
        if (string.Equals(name, BitpandaClient.Provider, StringComparison.OrdinalIgnoreCase))
            throw new InputException("Bitpanda wird automatisch abgerufen und lässt sich nicht von Hand einpflegen.");

        var people = store.GetPeople().Select(p => p.Name).ToList();
        return (name, people.FirstOrDefault(p => BankingStore.SameName(p, Text(person) ?? ""))
            ?? throw new InputException($"person fehlt oder ist unbekannt. Eingerichtet sind: {string.Join(", ", people)}."));
    }

    /// <summary>Die ISIN erkennt ein Wertpapier am zuverlässigsten wieder, erst ohne sie zählen Symbol und Name.</summary>
    private static Security SecurityOf(string? name, string? isin, string? symbol, string? type, string at)
    {
        var title = Text(name) ?? throw new InputException($"{at}.name fehlt, die Bezeichnung des Wertpapiers.");
        var code = Text(isin)?.Replace(" ", "").ToUpperInvariant();
        if (code is not null && !IsIsin(code))
            throw new InputException($"{at}.isin ist ungültig, die Prüfziffer passt nicht: {code}.");
        var ticker = Text(symbol)?.ToUpperInvariant();
        return new Security(code ?? ticker ?? title.ToUpperInvariant(), title, ticker, code, type is null ? "OTHER" : Choice(type, SecurityTypes, $"{at}.type"));
    }

    /// <summary>Prüfziffer nach ISO 6166: Buchstaben werden zu Zahlen, dann gilt das Luhn-Verfahren.</summary>
    public static bool IsIsin(string isin)
    {
        if (isin.Length != 12 || !isin.All(char.IsAsciiLetterOrDigit) || !isin[..2].All(char.IsAsciiLetterUpper) || !char.IsAsciiDigit(isin[11]))
            return false;
        var digits = string.Concat(isin.Select(c => char.IsAsciiDigit(c) ? c.ToString() : (char.ToUpperInvariant(c) - 'A' + 10).ToString()));
        return digits.Reverse().Select((c, i) => (c - '0') * (i % 2 + 1)).Sum(n => n / 10 + n % 10) % 10 == 0;
    }

    private DateOnly Day(DateOnly? day, string field) => day switch
    {
        null => throw new InputException($"{field} fehlt, als JJJJ-MM-TT."),
        // Ein Tag Spielraum, weil hier UTC gilt.
        { } value when value > DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(1) || value.Year < 1970 =>
            throw new InputException($"{field} liegt in der Zukunft oder vor 1970."),
        { } value => value,
    };

    private static string Currency(string? currency, string at) =>
        Text(currency)?.ToUpperInvariant() is { Length: 3 } code && code.All(char.IsAsciiLetterUpper)
            ? code
            : throw new InputException($"{at}.currency fehlt oder ist kein dreistelliger Code wie EUR.");

    private static string Choice(string? value, IReadOnlyList<string> allowed, string field) =>
        allowed.FirstOrDefault(option => string.Equals(option, Text(value), StringComparison.OrdinalIgnoreCase))
            ?? throw new InputException($"{field} fehlt oder ist unbekannt. Erlaubt sind: {string.Join(", ", allowed)}.");

    private static long Minor(decimal amount, string currency, string field)
    {
        if (Math.Abs(amount) > 1_000_000_000_000m)
            throw new InputException($"{field} ist zu groß.");
        try
        {
            return Money.ToMinorUnits(new Amount(currency, amount.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
        catch (FormatException error)
        {
            throw new InputException($"{field}: {error.Message}");
        }
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
