namespace FinanceBuddy.Banking.Analysis;

/// <param name="ExpenseMinor">Ausgaben als negative Zahl.</param>
public sealed record MonthTotal(DateOnly Month, long IncomeMinor, long ExpenseMinor)
{
    public long NetMinor => IncomeMinor + ExpenseMinor;

    /// <summary>Anteil der Einnahmen, der übrig bleibt. Ohne Einnahmen gibt es keine Quote.</summary>
    public decimal? SavingsRate => IncomeMinor > 0 ? (decimal)NetMinor / IncomeMinor : null;
}

/// <param name="Name">Gegenseite oder Kategorie.</param>
public sealed record GroupTotal(string Name, int Count, long SumMinor, IReadOnlyDictionary<DateOnly, long> ByMonth);

public sealed record BalancePoint(DateOnly Day, long AmountMinor);

/// <summary>Auswertungen über gebuchte Umsätze einer Währung. Vorgemerkte zählen nie mit.</summary>
public static class Statistics
{
    public static DateOnly MonthOf(DateOnly day) => new(day.Year, day.Month, 1);

    /// <summary>Die letzten Monate bis einschließlich dem Monat von <paramref name="today"/>.</summary>
    public static IReadOnlyList<DateOnly> LastMonths(DateOnly today, int count) =>
        [.. Enumerable.Range(0, count).Select(i => MonthOf(today).AddMonths(i - count + 1))];

    public static IReadOnlyList<MonthTotal> ByMonth(IEnumerable<Entry> entries, IReadOnlyList<DateOnly> months, string currency)
    {
        var byMonth = Counted(entries, currency).Where(e => e.Kind != EntryKind.Transfer).ToLookup(e => MonthOf(e.Date!.Value));
        return [.. months.Select(month => new MonthTotal(
            month,
            byMonth[month].Where(e => e.Kind == EntryKind.Income).Sum(e => e.AmountMinor),
            byMonth[month].Where(e => e.Kind == EntryKind.Expense).Sum(e => e.AmountMinor)))];
    }

    /// <summary>Summen je Gegenseite in den angegebenen Monaten, die größten zuerst.</summary>
    public static IReadOnlyList<GroupTotal> ByPartner(
        IEnumerable<Entry> entries, IReadOnlyList<DateOnly> months, string currency, EntryKind kind) =>
        ByGroup(entries, months, currency, kind, e => e.Partner);

    /// <summary>Summen je Kategorie in den angegebenen Monaten, die größten zuerst.</summary>
    /// <param name="uncategorized">Name der Zeile für Umsätze ohne Kategorie.</param>
    public static IReadOnlyList<GroupTotal> ByCategory(
        IEnumerable<Entry> entries, IReadOnlyList<DateOnly> months, string currency, EntryKind kind, string uncategorized) =>
        ByGroup(entries, months, currency, kind, e => e.Category?.Category.Name ?? uncategorized);

    private static IReadOnlyList<GroupTotal> ByGroup(
        IEnumerable<Entry> entries, IReadOnlyList<DateOnly> months, string currency, EntryKind kind, Func<Entry, string> name) =>
        [.. Counted(entries, currency)
            .Where(e => e.Kind == kind && months.Contains(MonthOf(e.Date!.Value)))
            .GroupBy(name, StringComparer.OrdinalIgnoreCase)
            .Select(group => new GroupTotal(
                group.Key, group.Count(), group.Sum(e => e.AmountMinor),
                group.GroupBy(e => MonthOf(e.Date!.Value)).ToDictionary(m => m.Key, m => m.Sum(e => e.AmountMinor))))
            .OrderByDescending(p => Math.Abs(p.SumMinor)).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Saldo am Ende jedes Tages, aus dem letzten Saldo und den Umsätzen zurückgerechnet. Beginnt erst dort, wo für jedes Konto
    /// Umsätze vorliegen, weil der Verlauf davor falsch wäre.
    /// </summary>
    public static IReadOnlyList<BalancePoint> BalanceHistory(
        IReadOnlyList<AccountBalance> accounts, IReadOnlyList<Entry> entries, string currency, DateOnly from, DateOnly today)
    {
        var included = accounts.Where(a => a.Balance is not null && a.Account.Currency == currency).ToList();
        var ids = included.Select(a => a.Account.Id).ToHashSet();
        var counted = Counted(entries, currency).Where(e => ids.Contains(e.Account.Id)).ToList();
        if (counted.Count == 0)
            return [];

        var known = counted.GroupBy(e => e.Account.Id).Max(account => account.Min(e => e.Date!.Value));
        var start = known > from ? known : from;
        var changes = counted.GroupBy(e => e.Date!.Value).ToDictionary(day => day.Key, day => day.Sum(e => e.AmountMinor));

        // Der Saldo enthält alles Gebuchte, auch wenn eine Bank den Buchungstag in die Zukunft legt.
        var amount = included.Sum(a => a.Balance!.AmountMinor) - changes.Where(c => c.Key > today).Sum(c => c.Value);
        var points = new List<BalancePoint>();
        for (var day = today; day >= start; day = day.AddDays(-1))
        {
            points.Add(new BalancePoint(day, amount));
            amount -= changes.GetValueOrDefault(day);
        }

        points.Reverse();
        return points;
    }

    private static IEnumerable<Entry> Counted(IEnumerable<Entry> entries, string currency) =>
        entries.Where(e => e.IsBooked && e.Date is not null && e.Currency == currency);
}
