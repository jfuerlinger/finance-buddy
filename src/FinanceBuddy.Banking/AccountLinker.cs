using System.Security.Cryptography;

namespace FinanceBuddy.Banking;

/// <summary>Verknüpfung fehlgeschlagen, die Meldung ist für den Benutzer gedacht.</summary>
public sealed class LinkException(string message) : Exception(message);

/// <summary>Holt die Freigabe bei der Bank und merkt sich die freigegebenen Konten.</summary>
public sealed class AccountLinker(EnableBankingClient client, BankingStore store, TimeProvider time)
{
    // Abstand zur Obergrenze der Bank, damit Uhrabweichungen nicht zur Ablehnung führen.
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromHours(1);

    /// <returns>Adresse, unter der die Freigabe bei der Bank erteilt wird.</returns>
    public async Task<string> StartAsync(string bankName, string country, string redirectUrl, CancellationToken ct = default)
    {
        country = country.ToUpperInvariant();
        var bank = (await client.GetBanksAsync(country, ct))
            .FirstOrDefault(b => string.Equals(b.Name, bankName, StringComparison.OrdinalIgnoreCase))
            ?? throw new LinkException($"Enable Banking kennt in {country} keine Bank namens '{bankName}'. Die Liste steht unter /banks?country={country}.");

        var state = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var aspsp = new Aspsp(bank.Name, bank.Country);
        var validUntil = time.GetUtcNow() + TimeSpan.FromSeconds(bank.MaximumConsentValidity) - SafetyMargin;
        var start = await client.StartAuthorizationAsync(aspsp, redirectUrl, state, validUntil, ct);
        store.SavePendingAuthorization(new PendingAuthorization(state, aspsp));
        return start.Url;
    }

    public async Task<IReadOnlyList<StoredAccount>> CompleteAsync(string code, string state, CancellationToken ct = default)
    {
        if (store.FindPendingAuthorization(state) is null)
            throw new LinkException("Diese Rückleitung gehört zu keiner offenen Freigabe. Bitte die Verknüpfung neu starten.");

        var session = await client.CreateSessionAsync(code, ct);
        var uids = session.Accounts.Where(a => a.Uid is not null).Select(a => a.Uid).ToHashSet();
        if (uids.Count == 0)
            throw new LinkException(
                "Die Freigabe enthält keine Konten. Im Restricted Mode muss das Konto zuerst im Control Panel von Enable Banking verknüpft werden.");

        store.SaveSession(session, state);
        return [.. store.GetAccounts().Where(a => uids.Contains(a.Uid))];
    }
}
