using FinanceBuddy.Banking.Depots;
using Npgsql;

namespace FinanceBuddy.Banking;

public sealed partial class BankingStore
{
    /// <summary>Speichert den vollständigen Bestand eines Depots, ganz oder gar nicht.</summary>
    /// <param name="day">Tag, für den der Bestand gilt. Ein früherer Stand desselben Tages wird ersetzt.</param>
    /// <returns>Kennung des Depots.</returns>
    public long SaveHoldings(string provider, string owner, DateTimeOffset at, DateOnly day, IReadOnlyList<Holding> holdings)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var (portfolio, name) = SavePortfolio(connection, provider, owner, at);
        // Ein nachgetragener älterer Bestand verdrängt den aktuellen nicht.
        Execute(connection, "UPDATE portfolios SET holdings_day = greatest(holdings_day, @day) WHERE id = @portfolio",
            ("@day", day), ("@portfolio", portfolio));
        Execute(connection, "DELETE FROM holdings WHERE portfolio_id = @portfolio AND day = @day", ("@portfolio", portfolio), ("@day", day));
        foreach (var holding in holdings)
            Execute(connection, """
                INSERT INTO holdings (portfolio_id, security_id, day, quantity, currency, value_minor, gain_minor)
                VALUES (@portfolio, @security, @day, @quantity, @currency, @value, @gain)
                """,
                ("@portfolio", portfolio), ("@security", SaveSecurity(connection, name, holding.Security)), ("@day", day),
                ("@quantity", holding.Quantity), ("@currency", holding.Currency), ("@value", holding.ValueMinor), ("@gain", holding.GainMinor));

        transaction.Commit();
        return portfolio;
    }

    /// <summary>Speichert Buchungen, ganz oder gar nicht. Eine bekannte Kennung ändert die vorhandene Buchung.</summary>
    public (long DepotId, int Added, int Updated) SaveDepotEntries(
        string provider, string owner, DateTimeOffset at, IReadOnlyList<DepotEntry> entries)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var (portfolio, name) = SavePortfolio(connection, provider, owner, at);
        var added = 0;
        foreach (var entry in entries)
        {
            // xmax ist nur bei einer neu eingefügten Zeile 0.
            var isNew = Query(connection, """
                INSERT INTO portfolio_entries
                    (portfolio_id, reference, day, kind, security_id, quantity, price, currency, amount_minor, fee_minor, tax_minor, note)
                VALUES (@portfolio, @reference, @day, @kind, @security, @quantity, @price, @currency, @amount, @fee, @tax, @note)
                ON CONFLICT (portfolio_id, reference) DO UPDATE SET
                    day = excluded.day, kind = excluded.kind, security_id = excluded.security_id, quantity = excluded.quantity,
                    price = excluded.price, currency = excluded.currency, amount_minor = excluded.amount_minor,
                    fee_minor = excluded.fee_minor, tax_minor = excluded.tax_minor, note = excluded.note
                RETURNING xmax = 0
                """, row => row.GetBoolean(0),
                ("@portfolio", portfolio), ("@reference", entry.Reference), ("@day", entry.Day), ("@kind", entry.Kind),
                ("@security", entry.Security is null ? null : SaveSecurity(connection, name, entry.Security)),
                ("@quantity", entry.Quantity), ("@price", entry.Price), ("@currency", entry.Currency), ("@amount", entry.AmountMinor),
                ("@fee", entry.FeeMinor), ("@tax", entry.TaxMinor), ("@note", entry.Note)).Single();
            added += isNew ? 1 : 0;
        }

        transaction.Commit();
        return (portfolio, added, entries.Count - added);
    }

    /// <summary>Buchungen eines Depots, die neuesten zuerst.</summary>
    public IReadOnlyList<DepotEntry> GetDepotEntries(long depotId, int limit = int.MaxValue)
    {
        using var connection = Open();
        return Query(connection, """
            SELECT e.reference, e.day, e.kind, s.provider_id, s.name, s.symbol, s.isin, s.kind, e.quantity, e.price, e.currency,
                   e.amount_minor, e.fee_minor, e.tax_minor, e.note, e.id
            FROM portfolio_entries e LEFT JOIN securities s ON s.id = e.security_id
            WHERE e.portfolio_id = @depot ORDER BY e.day DESC, e.id DESC LIMIT @limit
            """,
            row => new DepotEntry(
                row.GetString(0), row.GetFieldValue<DateOnly>(1), row.GetString(2),
                row.IsDBNull(3) ? null : new Security(row.GetString(3), row.GetString(4), TextOrNull(row, 5), TextOrNull(row, 6), row.GetString(7)),
                DecimalOrNull(row, 8), DecimalOrNull(row, 9), row.GetString(10), row.GetInt64(11), LongOrNull(row, 12), LongOrNull(row, 13),
                TextOrNull(row, 14), row.GetInt64(15)),
            ("@depot", depotId), ("@limit", limit));
    }

    /// <returns>Falsch, wenn es die Buchung in diesem Depot nicht gibt.</returns>
    public bool DeleteDepotEntry(long depotId, long entryId)
    {
        using var connection = Open();
        return Query(connection, "DELETE FROM portfolio_entries WHERE portfolio_id = @depot AND id = @entry RETURNING id",
            row => row.GetInt64(0), ("@depot", depotId), ("@entry", entryId)).Count > 0;
    }

    /// <summary>Löscht ein Depot samt allen Beständen und Buchungen.</summary>
    /// <returns>Falsch, wenn es das Depot nicht gibt.</returns>
    public bool DeleteDepot(long depotId)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "DELETE FROM holdings WHERE portfolio_id = @depot", ("@depot", depotId));
        Execute(connection, "DELETE FROM portfolio_entries WHERE portfolio_id = @depot", ("@depot", depotId));
        var found = Query(connection, "DELETE FROM portfolios WHERE id = @depot RETURNING id", row => row.GetInt64(0), ("@depot", depotId)).Count > 0;
        transaction.Commit();
        return found;
    }

    /// <summary>Schreibweisen wie „flatex“ und „Flatex“ meinen denselben Anbieter, die zuerst verwendete bleibt.</summary>
    private static (long Id, string Provider) SavePortfolio(NpgsqlConnection connection, string provider, string owner, DateTimeOffset at)
    {
        var name = Query(connection, "SELECT provider FROM portfolios WHERE lower(provider) = lower(@provider) LIMIT 1",
            row => row.GetString(0), ("@provider", provider)).FirstOrDefault() ?? provider;
        var id = Query(connection, """
            INSERT INTO portfolios (provider, person_id, last_synced_at)
            SELECT @provider, id, @at FROM people WHERE name = @owner
            ON CONFLICT (provider, person_id) DO UPDATE SET last_synced_at = excluded.last_synced_at
            RETURNING id
            """, row => row.GetInt64(0), ("@provider", name), ("@owner", owner), ("@at", at)).Single();
        return (id, name);
    }

    private static long SaveSecurity(NpgsqlConnection connection, string provider, Security security) => Query(connection, """
        INSERT INTO securities (provider, provider_id, name, symbol, isin, kind)
        VALUES (@provider, @providerId, @name, @symbol, @isin, @kind)
        ON CONFLICT (provider, provider_id) DO UPDATE SET
            name = excluded.name, symbol = coalesce(excluded.symbol, securities.symbol),
            isin = coalesce(excluded.isin, securities.isin), kind = excluded.kind
        RETURNING id
        """, row => row.GetInt64(0),
        ("@provider", provider), ("@providerId", security.ProviderId), ("@name", security.Name),
        ("@symbol", security.Symbol), ("@isin", security.Isin), ("@kind", security.Kind)).Single();

    /// <summary>Alle Depots mit dem neuesten Bestand, die wertvollsten Positionen zuerst.</summary>
    public IReadOnlyList<StoredDepot> GetDepots()
    {
        using var connection = Open();
        var holdings = Query(connection, """
            SELECT h.portfolio_id, s.provider_id, s.name, s.symbol, s.isin, s.kind, h.quantity, h.currency, h.value_minor, h.gain_minor
            FROM holdings h JOIN portfolios d ON d.id = h.portfolio_id AND d.holdings_day = h.day JOIN securities s ON s.id = h.security_id
            ORDER BY h.value_minor DESC NULLS LAST, s.name
            """,
            row => (DepotId: row.GetInt64(0), Holding: new Holding(
                new Security(row.GetString(1), row.GetString(2), TextOrNull(row, 3), TextOrNull(row, 4), row.GetString(5)),
                row.GetDecimal(6), row.GetString(7), LongOrNull(row, 8), LongOrNull(row, 9))))
            .ToLookup(h => h.DepotId, h => h.Holding);
        return Query(connection, """
            SELECT d.id, d.provider, p.name, d.last_synced_at, d.holdings_day FROM portfolios d JOIN people p ON p.id = d.person_id ORDER BY d.provider, p.id
            """,
            row => new StoredDepot(row.GetInt64(0), row.GetString(1), row.GetString(2), Time(row, 3), DateOrNull(row, 4), [.. holdings[row.GetInt64(0)]]));
    }

    private static decimal? DecimalOrNull(NpgsqlDataReader row, int column) => row.IsDBNull(column) ? null : row.GetDecimal(column);

    private static long? LongOrNull(NpgsqlDataReader row, int column) => row.IsDBNull(column) ? null : row.GetInt64(column);
}
