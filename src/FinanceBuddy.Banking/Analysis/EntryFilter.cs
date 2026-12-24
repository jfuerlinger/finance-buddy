using System.Globalization;

namespace FinanceBuddy.Banking.Analysis;

/// <summary>Filter der Umsatzliste. Fehlende Angaben schränken nicht ein.</summary>
/// <param name="From">Erster Tag. Vorgemerkte Umsätze ohne Datum bleiben sichtbar.</param>
/// <param name="Uncategorized">Nur Umsätze, denen noch eine Kategorie fehlt. Umbuchungen brauchen keine.</param>
/// <param name="MinMinor">Kleinster Betrag ohne Vorzeichen.</param>
public sealed record EntryFilter(
    string? Search = null, long? AccountId = null, EntryKind? Kind = null, bool PendingOnly = false,
    DateOnly? From = null, DateOnly? To = null, string? Partner = null, long? MinMinor = null, long? MaxMinor = null,
    long? CategoryId = null, bool Uncategorized = false)
{
    private static readonly CompareInfo Compare = CultureInfo.InvariantCulture.CompareInfo;

    public bool Matches(Entry entry) =>
        (AccountId is null || entry.Account.Id == AccountId)
        && (Kind is null || entry.Kind == Kind)
        && (!PendingOnly || !entry.IsBooked)
        && (From is null || entry.Date is null || entry.Date >= From)
        && (To is null || entry.Date is null || entry.Date <= To)
        && (Partner is null || string.Equals(entry.Partner, Partner, StringComparison.OrdinalIgnoreCase))
        && (MinMinor is null || Math.Abs(entry.AmountMinor) >= MinMinor)
        && (MaxMinor is null || Math.Abs(entry.AmountMinor) <= MaxMinor)
        && (CategoryId is null || entry.Category?.Category.Id == CategoryId)
        && (!Uncategorized || entry is { IsTransfer: false, Category: null })
        && MatchesSearch(entry);

    /// <summary>Jedes Wort muss vorkommen. „cafe“ findet auch „Café“.</summary>
    private bool MatchesSearch(Entry entry)
    {
        if (string.IsNullOrWhiteSpace(Search))
            return true;

        var text = string.Join('\n',
            entry.Partner, entry.Transaction.Counterparty, entry.Transaction.Description, entry.Transaction.Reference,
            entry.Transaction.CounterpartyAccount, entry.Transaction.BankCode);
        return Search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
            Compare.IndexOf(text, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);
    }
}
