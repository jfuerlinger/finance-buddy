using FinanceBuddy.Banking;

namespace FinanceBuddy.Web;

public static class BankingEndpoints
{
    public static void MapBankingEndpoints(this WebApplication app)
    {
        app.MapGet("/", () => Results.Redirect("/accounts"));

        app.MapGet("/people", (BankingStore store) => store.GetPeople().Select(p => p.Name));

        app.MapGet("/banks", async (string country, BankingSettings settings, Func<string, EnableBankingClient> clientFor, CancellationToken ct) =>
            (await clientFor(settings.AnyApplicationId).GetBanksAsync(country.ToUpperInvariant(), ct)).Select(bank => new
            {
                bank.Name,
                bank.Country,
                MaximumConsentDays = bank.MaximumConsentValidity / 86400,
                bank.Beta,
            }));

        app.MapGet("/connect", async (string? person, string bank, string country, AccountLinker linker, BankingSettings settings, CancellationToken ct) =>
            Results.Redirect(await linker.StartAsync(person, bank, country, settings.RedirectUrl, ct)));

        app.MapGet("/callback", CompleteAsync);

        app.MapPost("/sync", async (BankingStore store, AccountSync sync, CancellationToken ct) =>
            await SyncAsync(store.GetAccounts(), sync, afterAuthorization: false, ct));

        app.MapGet("/accounts", (string? person, BankingStore store, TimeProvider time) => store.GetAccounts()
            .Where(account => person is null || account.Owners.Any(owner => BankingStore.SameName(owner, person)))
            .Select(account => new
        {
            account.Id,
            account.Owners,
            Bank = account.BankName,
            account.Name,
            account.Iban,
            account.ValidUntil,
            DaysLeft = (int)(account.ValidUntil - time.GetUtcNow()).TotalDays,
            account.LastSyncedAt,
            Balances = store.GetLatestBalances(account.Id).Select(b => new { b.Type, Amount = Money.Format(b.AmountMinor, b.Currency) }),
        }));

        app.MapGet("/accounts/{id:long}/transactions", (long id, BankingStore store) => store.GetTransactions(id).Select(t => new
        {
            t.Status,
            t.BookingDate,
            Amount = Money.Format(t.AmountMinor, t.Currency),
            t.Counterparty,
            t.CounterpartyAccount,
            t.Description,
            t.ValueDate,
            t.BankCode,
            t.Reference,
            t.MerchantCategory,
        }));
    }

    private static async Task<IResult> CompleteAsync(
        string? code, string? state, string? error, AccountLinker linker, AccountSync sync, CancellationToken ct)
    {
        if (error is not null)
            throw new LinkException($"Die Bank hat die Freigabe nicht erteilt ({error}).");
        if (code is null || state is null)
            throw new LinkException("In der Rückleitung fehlen code oder state.");

        // Sofort abrufen: Die volle Historie gibt es oft nur kurz nach der Freigabe, bei N26 15 Minuten lang.
        return await SyncAsync(await linker.CompleteAsync(code, state, ct), sync, afterAuthorization: true, ct);
    }

    /// <summary>Ein Fehler bei einem Konto hält die übrigen nicht auf.</summary>
    private static async Task<IResult> SyncAsync(
        IReadOnlyList<StoredAccount> accounts, AccountSync sync, bool afterAuthorization, CancellationToken ct)
    {
        var results = new List<object>();
        var status = StatusCodes.Status200OK;
        foreach (var account in accounts)
        {
            try
            {
                var result = await sync.SyncAsync(account, afterAuthorization, ct);
                results.Add(new { account.Id, account.Owners, Bank = account.BankName, result.NewTransactions });
            }
            catch (Exception error) when (ErrorResponses.StatusOf(error) is { } failure)
            {
                status = failure;
                results.Add(new { account.Id, account.Owners, Bank = account.BankName, Error = ErrorResponses.Explain(error) });
            }
        }

        return Results.Json(results, statusCode: status);
    }
}
