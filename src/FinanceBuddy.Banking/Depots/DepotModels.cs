namespace FinanceBuddy.Banking.Depots;

/// <summary>Wertpapier, Kryptowert oder Guthaben, wie der Anbieter es führt.</summary>
/// <param name="ProviderId">Kennung beim Anbieter, dort eindeutig und dauerhaft.</param>
public sealed record Security(string ProviderId, string Name, string? Symbol, string? Isin, string Kind)
{
    /// <summary>Art für Guthaben in einer Währung wie Euro.</summary>
    public const string Cash = "CASH";
}

/// <summary>Bestand mit Wert und Gewinn, beide in <paramref name="Currency"/>.</summary>
public sealed record Holding(Security Security, decimal Quantity, string Currency, long? ValueMinor, long? GainMinor);

/// <param name="LastSyncedAt">Letzter Abruf oder letzte Eingabe.</param>
/// <param name="HoldingsDay">Tag, für den der Bestand gilt. Leer, solange es nur Buchungen gibt.</param>
public sealed record StoredDepot(
    long Id, string Provider, string Owner, DateTimeOffset LastSyncedAt, DateOnly? HoldingsDay, IReadOnlyList<Holding> Holdings);

/// <summary>Buchung in einem Depot, etwa ein Kauf oder eine Dividende.</summary>
/// <param name="Reference">Kennung beim Anbieter, im Depot eindeutig.</param>
/// <param name="AmountMinor">Zahlung nach Gebühren und Steuern, Ausgaben negativ.</param>
public sealed record DepotEntry(
    string Reference, DateOnly Day, string Kind, Security? Security, decimal? Quantity, decimal? Price, string Currency,
    long AmountMinor, long? FeeMinor, long? TaxMinor, string? Note, long Id = 0);

/// <summary>Der Anbieter hat den Abruf abgelehnt oder unverständlich geantwortet.</summary>
public sealed class DepotException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
