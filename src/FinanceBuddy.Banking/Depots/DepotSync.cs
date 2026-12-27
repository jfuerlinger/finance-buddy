namespace FinanceBuddy.Banking.Depots;

/// <summary>Ruft den Bestand eines Depots ab und speichert ihn als Stand des Tages.</summary>
/// <param name="clientFor">Liefert den Client zum Namen der Person.</param>
public sealed class DepotSync(Func<string, BitpandaClient> clientFor, BankingStore store, TimeProvider time)
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");

    /// <returns>Anzahl der Positionen.</returns>
    public async Task<int> SyncAsync(string person, CancellationToken ct = default)
    {
        var holdings = await clientFor(person).GetHoldingsAsync(ct);
        var now = time.GetUtcNow();
        store.SaveHoldings(BitpandaClient.Provider, person, now, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Zone).DateTime), holdings);
        return holdings.Count;
    }
}
