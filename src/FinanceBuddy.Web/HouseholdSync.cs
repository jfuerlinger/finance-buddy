using FinanceBuddy.Banking;
using FinanceBuddy.Banking.Depots;

namespace FinanceBuddy.Web;

/// <param name="FailureStatus">HTTP-Status des Fehlers, leer bei Erfolg.</param>
public sealed record SyncOutcome(StoredAccount Account, int NewTransactions, string? Error = null, int? FailureStatus = null);

/// <param name="FailureStatus">HTTP-Status des Fehlers, leer bei Erfolg.</param>
public sealed record DepotOutcome(string Provider, string Owner, int Positions, string? Error = null, int? FailureStatus = null);

/// <summary>Ruft mehrere Konten nacheinander ab. Ein Fehler bei einem Konto hält die übrigen nicht auf.</summary>
public sealed class HouseholdSync(AccountSync sync, DepotSync depots, BankingSettings settings)
{
    public async Task<IReadOnlyList<SyncOutcome>> RunAsync(
        IReadOnlyList<StoredAccount> accounts, bool afterAuthorization = false, CancellationToken ct = default)
    {
        var outcomes = new List<SyncOutcome>();
        foreach (var account in accounts)
        {
            try
            {
                outcomes.Add(new SyncOutcome(account, (await sync.SyncAsync(account, afterAuthorization, ct)).NewTransactions));
            }
            catch (Exception error) when (ErrorResponses.StatusOf(error) is { } status)
            {
                outcomes.Add(new SyncOutcome(account, 0, ErrorResponses.Explain(error), status));
            }
        }

        return outcomes;
    }

    /// <summary>Ruft alle eingerichteten Depots ab.</summary>
    public async Task<IReadOnlyList<DepotOutcome>> RunDepotsAsync(CancellationToken ct = default)
    {
        var outcomes = new List<DepotOutcome>();
        foreach (var owner in settings.BitpandaOwners)
        {
            try
            {
                outcomes.Add(new DepotOutcome(BitpandaClient.Provider, owner, await depots.SyncAsync(owner, ct)));
            }
            catch (Exception error) when (ErrorResponses.StatusOf(error) is { } status)
            {
                outcomes.Add(new DepotOutcome(BitpandaClient.Provider, owner, 0, ErrorResponses.Explain(error), status));
            }
        }

        return outcomes;
    }
}
