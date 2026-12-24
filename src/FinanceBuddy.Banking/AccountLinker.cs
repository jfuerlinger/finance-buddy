using System.Security.Cryptography;

namespace FinanceBuddy.Banking;

/// <summary>Verknüpfung fehlgeschlagen, die Meldung ist für den Benutzer gedacht.</summary>
public sealed class LinkException(string message) : Exception(message);

/// <summary>Holt die Freigabe bei der Bank und merkt sich die freigegebenen Konten.</summary>
/// <param name="clientFor">Liefert den Client zur Application ID einer Person.</param>
public sealed class AccountLinker(Func<string, EnableBankingClient> clientFor, BankingStore store, TimeProvider time)
{
    // Abstand zur Obergrenze der Bank, damit Uhrabweichungen nicht zur Ablehnung führen.
    private static readonly TimeSpan SafetyMargin = TimeSpan.FromHours(1);

    /// <returns>Adresse, unter der die Freigabe bei der Bank erteilt wird.</returns>
    public async Task<string> StartAsync(
        string? personName, string bankName, string country, string redirectUrl, CancellationToken ct = default)
    {
        var person = FindPerson(personName);
        var client = clientFor(person.ApplicationId);
        country = country.ToUpperInvariant();
        var bank = (await client.GetBanksAsync(country, ct))
            .FirstOrDefault(b => string.Equals(b.Name, bankName, StringComparison.OrdinalIgnoreCase))
            ?? throw new LinkException($"Enable Banking kennt in {country} keine Bank namens '{bankName}'. Die Liste steht unter /banks?country={country}.");

        var state = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var aspsp = new Aspsp(bank.Name, bank.Country);
        var validUntil = time.GetUtcNow() + TimeSpan.FromSeconds(bank.MaximumConsentValidity) - SafetyMargin;
        var start = await client.StartAuthorizationAsync(aspsp, redirectUrl, state, validUntil, ct);
        store.SavePendingAuthorization(new PendingAuthorization(state, aspsp, person.ApplicationId));
        return start.Url;
    }

    public async Task<IReadOnlyList<StoredAccount>> CompleteAsync(string code, string state, CancellationToken ct = default)
    {
        var pending = store.FindPendingAuthorization(state)
            ?? throw new LinkException("Diese Rückleitung gehört zu keiner offenen Freigabe. Bitte die Verknüpfung neu starten.");

        var session = await clientFor(pending.ApplicationId).CreateSessionAsync(code, ct);
        var uids = session.Accounts.Where(a => a.Uid is not null).Select(a => a.Uid).ToHashSet();
        if (uids.Count == 0)
            throw new LinkException(
                "Die Freigabe enthält keine Konten. Im Restricted Mode muss das Konto zuerst im Control Panel von Enable Banking verknüpft werden.");

        store.SaveSession(session, state);
        return [.. store.GetAccounts().Where(a => uids.Contains(a.Uid))];
    }

    private PersonSettings FindPerson(string? name)
    {
        var people = store.GetPeople();
        var names = string.Join(", ", people.Select(p => p.Name));
        if (people.Count == 0)
            throw new LinkException("Es ist noch keine Person eingerichtet. Siehe docs/enable-banking.md.");
        if (name is null)
            return people.Count == 1 ? people[0] : throw new LinkException($"Bitte mit person=… angeben, wessen Konto verknüpft wird: {names}.");

        return people.FirstOrDefault(p => BankingStore.SameName(p.Name, name))
            ?? throw new LinkException($"'{name}' ist nicht eingerichtet. Bekannt sind: {names}.");
    }
}
