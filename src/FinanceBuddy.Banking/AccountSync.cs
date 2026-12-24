namespace FinanceBuddy.Banking;

public sealed record SyncResult(int NewTransactions);

public sealed class DailyLimitException(string message) : Exception(message);

/// <summary>Ruft Saldo und Umsätze eines Kontos ab und speichert sie.</summary>
public sealed class AccountSync(EnableBankingClient client, BankingStore store, TimeProvider time)
{
    // Viele Banken erlauben ohne anwesenden Benutzer nur etwa vier Abrufe pro Tag.
    private const int MaxFetchesPerDay = 4;

    // Überlappung, damit nachträglich geänderte oder verspätete Buchungen ankommen.
    private const int OverlapDays = 30;

    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    /// <param name="afterAuthorization">
    /// Direkt nach einer Freigabe liefert die Bank die volle Historie, und der Benutzer ist anwesend.
    /// Dann gilt das Tageslimit nicht, und alles Verfügbare wird neu geladen.
    /// </param>
    public async Task<SyncResult> SyncAsync(StoredAccount account, bool afterAuthorization = false, CancellationToken ct = default)
    {
        await _oneAtATime.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            if (!afterAuthorization && store.CountFetchAttemptsSince(account.Id, now.AddHours(-24)) >= MaxFetchesPerDay)
                throw new DailyLimitException(
                    $"Für dieses Konto gab es in den letzten 24 Stunden schon {MaxFetchesPerDay} Abrufe. Mehr erlauben viele Banken nicht.");

            store.RecordFetchAttempt(account.Id, now);
            var (from, transactions) = await FetchTransactionsAsync(account, afterAuthorization, ct);
            var balances = await client.GetBalancesAsync(account.Uid, ct);
            return new SyncResult(store.SaveFetch(account.Id, now, from, balances, transactions));
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task<(DateOnly? From, IReadOnlyList<Transaction> Transactions)> FetchTransactionsAsync(
        StoredAccount account, bool fullHistory, CancellationToken ct)
    {
        if (fullHistory || account.LastSyncedAt is not { } last)
            return (null, await client.GetTransactionsAsync(account.Uid, null, FetchStrategy.Longest, ct));

        var from = DateOnly.FromDateTime(last.UtcDateTime).AddDays(-OverlapDays);
        try
        {
            return (from, await client.GetTransactionsAsync(account.Uid, from, FetchStrategy.Default, ct));
        }
        catch (EnableBankingException error) when (error.ErrorCode == "WRONG_TRANSACTIONS_PERIOD")
        {
            // Der letzte Abruf liegt zu lange zurück. Dann nehmen, was die Bank noch liefert.
            return (null, await client.GetTransactionsAsync(account.Uid, from, FetchStrategy.Longest, ct));
        }
    }
}
