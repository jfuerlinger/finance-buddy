using FinanceBuddy.Banking;
using FinanceBuddy.Banking.Depots;

namespace FinanceBuddy.Web;

/// <summary>
/// Depots lesen und einpflegen. Jede neue Adresse braucht einen Eintrag in Operations.cs in FinanceBuddy.Tools, das prüft ein Test.
/// </summary>
public static class DepotEndpoints
{
    public static void MapDepotEndpoints(this WebApplication app)
    {
        app.MapGet("/portfolios", (string? person, BankingStore store) => store.GetDepots()
            .Where(depot => person is null || BankingStore.SameName(depot.Owner, person))
            .Select(depot => new
            {
                depot.Id,
                depot.Provider,
                Person = depot.Owner,
                depot.LastSyncedAt,
                depot.HoldingsDay,
                Holdings = depot.Holdings.Select(h => new
                {
                    h.Security.Name,
                    h.Security.Isin,
                    h.Security.Symbol,
                    Type = h.Security.Kind,
                    h.Quantity,
                    h.Currency,
                    Value = Major(h.ValueMinor, h.Currency),
                    Gain = Major(h.GainMinor, h.Currency),
                }),
            }));

        app.MapPut("/portfolios/holdings", (HoldingsInput input, DepotImport import) =>
        {
            var (id, positions) = import.SaveHoldings(input);
            return new { Id = id, Positions = positions };
        });

        app.MapGet("/portfolios/{id:long}/entries", (long id, BankingStore store) => store.GetDepotEntries(id).Select(e => new
        {
            e.Id,
            e.Reference,
            e.Day,
            e.Kind,
            e.Security?.Name,
            e.Security?.Isin,
            e.Security?.Symbol,
            Type = e.Security?.Kind,
            e.Quantity,
            e.Price,
            Amount = Major(e.AmountMinor, e.Currency),
            e.Currency,
            Fee = Major(e.FeeMinor, e.Currency),
            Tax = Major(e.TaxMinor, e.Currency),
            e.Note,
        }));

        app.MapPost("/portfolios/entries", (EntriesInput input, DepotImport import) =>
        {
            var (id, added, updated) = import.SaveEntries(input);
            return new { Id = id, Added = added, Updated = updated };
        });

        app.MapPost("/portfolios/import/trade-republic", (TradeRepublicInput input, DepotImport import) =>
        {
            var result = import.ImportTradeRepublic(input);
            return new { Id = result.DepotId, result.Added, result.Updated, result.Skipped };
        });

        app.MapDelete("/portfolios/{id:long}/entries/{entryId:long}", (long id, long entryId, BankingStore store) =>
            store.DeleteDepotEntry(id, entryId) ? new { Deleted = true } : throw new InputException("Diese Buchung gibt es in diesem Depot nicht.", notFound: true));

        app.MapDelete("/portfolios/{id:long}", (long id, BankingStore store) =>
            store.DeleteDepot(id) ? new { Deleted = true } : throw new InputException("Dieses Depot gibt es nicht.", notFound: true));
    }

    private static decimal? Major(long? minor, string currency) => minor is { } value ? Money.ToMajorUnits(value, currency) : null;
}
