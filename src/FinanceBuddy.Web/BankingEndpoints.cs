using FinanceBuddy.Banking;

namespace FinanceBuddy.Web;

public static class BankingEndpoints
{
    public static void MapBankingEndpoints(this WebApplication app)
    {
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

        app.MapPost("/sync", async (BankingStore store, HouseholdSync sync, CancellationToken ct) =>
            Describe(await sync.RunAsync(store.GetAccounts(), ct: ct), await sync.RunDepotsAsync(ct)));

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
        string? code, string? state, string? error, HttpRequest request, AccountLinker linker, HouseholdSync sync, CancellationToken ct)
    {
        if (error is not null)
            throw new LinkException($"Die Bank hat die Freigabe nicht erteilt ({error}).");
        if (code is null || state is null)
            throw new LinkException("In der Rückleitung fehlen code oder state.");

        // Sofort abrufen: Die volle Historie gibt es oft nur kurz nach der Freigabe, bei N26 15 Minuten lang.
        var outcomes = await sync.RunAsync(await linker.CompleteAsync(code, state, ct), afterAuthorization: true, ct);
        if (!ErrorResponses.WantsPage(request))
            return Describe(outcomes, []);

        var failed = outcomes.Any(o => o.Error is not null);
        return Results.Redirect("/einstellungen/verbindungen?verbunden=" + (failed ? "unvollstaendig" : "ja"));
    }

    private static IResult Describe(IReadOnlyList<SyncOutcome> outcomes, IReadOnlyList<DepotOutcome> depots) => Results.Json(
        outcomes.Select(o => o.Error is null
            ? (object)new { o.Account.Id, o.Account.Owners, Bank = o.Account.BankName, o.NewTransactions }
            : new { o.Account.Id, o.Account.Owners, Bank = o.Account.BankName, o.Error })
            .Concat(depots.Select(d => d.Error is null
                ? (object)new { Depot = d.Provider, d.Owner, d.Positions }
                : new { Depot = d.Provider, d.Owner, d.Error })),
        statusCode: outcomes.Select(o => o.FailureStatus).Concat(depots.Select(d => d.FailureStatus)).LastOrDefault(status => status is not null) ?? StatusCodes.Status200OK);
}
