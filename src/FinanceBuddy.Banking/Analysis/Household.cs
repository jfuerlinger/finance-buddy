using FinanceBuddy.Banking.Categories;

namespace FinanceBuddy.Banking.Analysis;

public enum EntryKind
{
    Income,
    Expense,

    /// <summary>Umbuchung zwischen Konten des Haushalts, zählt weder als Einnahme noch als Ausgabe.</summary>
    Transfer,
}

/// <summary>Umsatz samt Konto und Einordnung.</summary>
/// <param name="Category">Leer bei Umbuchungen und solange kein ähnlicher Umsatz eine Kategorie hat.</param>
public sealed record Entry(
    long Id, StoredAccount Account, StoredTransaction Transaction, bool IsTransfer, AssignedCategory? Category = null)
{
    public bool IsBooked => Transaction.Status == BankingStore.Booked;

    public DateOnly? Date => Transaction.BookingDate ?? Transaction.ValueDate;

    public long AmountMinor => Transaction.AmountMinor;

    public string Currency => Transaction.Currency;

    public EntryKind Kind => IsTransfer ? EntryKind.Transfer : AmountMinor < 0 ? EntryKind.Expense : EntryKind.Income;

    /// <summary>Anzeigename der Gegenseite. Fehlt er, hilft die erste Zeile des Buchungstexts.</summary>
    public string Partner => FirstLine(Transaction.Counterparty) ?? FirstLine(Transaction.Description) ?? "Ohne Angabe";

    private static string? FirstLine(string? text) =>
        text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
}

/// <summary>Konto mit dem Saldo, der angezeigt und zurückgerechnet wird. Ohne Abruf gibt es noch keinen Saldo.</summary>
public sealed record AccountBalance(StoredAccount Account, StoredBalance? Balance);

/// <summary>Konten und Umsätze des Haushalts oder einer Person, geladen für eine Auswertung.</summary>
public sealed class Household
{
    // Gebuchter Saldo vor verfügbarem, weil nur er zu den gebuchten Umsätzen passt.
    // Arten: https://enablebanking.com/docs/api/reference/#balancestatus
    private static readonly string[] BalancePreference = ["ITBD", "CLBD", "XPCD", "ITAV", "CLAV"];

    private Household(IReadOnlyList<AccountBalance> accounts, IReadOnlyList<Entry> entries, IReadOnlyList<Category> categories)
    {
        Accounts = accounts;
        Entries = entries;
        Categories = categories;
    }

    public IReadOnlyList<AccountBalance> Accounts { get; }

    /// <summary>Vorgemerkte zuerst, dann die neuesten.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>Alle Kategorien des Haushalts nach Namen.</summary>
    public IReadOnlyList<Category> Categories { get; }

    /// <summary>Währungen der Konten und Umsätze, Euro zuerst. Beträge verschiedener Währungen werden nie addiert.</summary>
    public IReadOnlyList<string> Currencies =>
        [.. Accounts.Select(a => a.Account.Currency).Concat(Entries.Select(e => e.Currency)).Distinct().OrderBy(c => c != "EUR").ThenBy(c => c)];

    /// <param name="person">Nur Konten dieser Person, ohne Angabe der ganze Haushalt.</param>
    public static Household Load(BankingStore store, string? person = null)
    {
        var all = store.GetAccounts();
        // Auch bei nur einer Person gelten Überweisungen an den übrigen Haushalt als Umbuchung.
        var ownIbans = all.Select(a => Normalize(a.Iban)).OfType<string>().ToHashSet();
        var visible = all
            .Where(a => person is null || a.Owners.Any(owner => BankingStore.SameName(owner, person)))
            .ToDictionary(a => a.Id);

        // Gelernt wird vom ganzen Haushalt, damit eine Kategorie in jeder Ansicht gleich ist.
        var transactions = store.GetAllTransactions();
        var categories = store.GetCategories();
        var byId = categories.ToDictionary(c => c.Id);
        var decisions = store.GetCategoryDecisions();
        var chosen = decisions.ToDictionary(d => d.TransactionId, d => new AssignedCategory(byId[d.CategoryId]));
        var learner = new CategoryLearner(decisions, transactions.Select(t => t.Transaction));

        var entries = transactions
            .Where(t => visible.ContainsKey(t.AccountId))
            .Select(t =>
            {
                var isTransfer = Normalize(t.Transaction.CounterpartyAccount) is { } other && ownIbans.Contains(other);
                return new Entry(t.Id, visible[t.AccountId], t.Transaction, isTransfer,
                    isTransfer ? null : chosen.GetValueOrDefault(t.Id) ?? Learned(t.Transaction));
            })
            .OrderBy(e => e.IsBooked).ThenByDescending(e => e.Date).ThenByDescending(e => e.Id);

        return new Household(
            [.. visible.Values.Select(a => new AccountBalance(a, ChooseBalance(store.GetLatestBalances(a.Id), a.Currency)))],
            [.. entries],
            categories);

        AssignedCategory? Learned(StoredTransaction transaction) =>
            learner.Suggest(transaction) is { } example ? new AssignedCategory(byId[example.CategoryId], example) : null;
    }

    private static StoredBalance? ChooseBalance(IReadOnlyList<StoredBalance> balances, string currency) => balances
        .Where(b => b.Currency == currency)
        .MinBy(b => Array.IndexOf(BalancePreference, b.Type) is >= 0 and var rank ? rank : BalancePreference.Length);

    private static string? Normalize(string? iban) =>
        string.IsNullOrWhiteSpace(iban) ? null : iban.Replace(" ", "").ToUpperInvariant();
}
