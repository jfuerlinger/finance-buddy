using FinanceBuddy.Banking.Analysis;
using FinanceBuddy.Banking.Categories;

namespace FinanceBuddy.Banking.Tests;

public sealed class AnalysisTests
{
    private static readonly DateOnly Today = new(2026, 12, 24);
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly DateOnly December = new(2026, 12, 1);
    private static readonly IReadOnlyList<DateOnly> Months = [November, December];

    private static readonly StoredAccount Own = Account(1);
    private static readonly StoredAccount Joint = Account(2);

    private static long _nextId;

    private static StoredAccount Account(long id, string currency = "EUR") =>
        new(id, $"uid-{id}", "Testbank", $"Konto {id}", null, currency, Sample.Now.AddDays(180), Sample.Now, "app-anna", ["Anna"]);

    private static Entry Item(
        long cents, string? date, string partner = "Supermarkt", string status = "BOOK", bool transfer = false,
        string currency = "EUR", StoredAccount? account = null, string? text = null) =>
        new(++_nextId, account ?? Own, new StoredTransaction(
            status, date is null ? null : DateOnly.Parse(date), cents, currency, partner, text), transfer);

    private static AccountBalance With(StoredAccount account, long cents) =>
        new(account, new StoredBalance("ITBD", cents, account.Currency, Sample.Now));

    [Fact]
    public void Monatssummen_ohne_Umbuchungen_vorgemerkte_und_fremde_Waehrung()
    {
        Entry[] entries =
        [
            Item(200000, "2026-12-01", "Arbeitgeber"),
            Item(-50000, "2026-12-02"),
            Item(-10000, "2026-11-30"),
            Item(-70000, "2026-12-03", transfer: true),
            Item(-900, "2026-12-24", status: "PDNG"),
            Item(-800, "2026-12-04", currency: "USD"),
            Item(-700, "2026-10-31"),
        ];

        var months = Statistics.ByMonth(entries, Months, "EUR");

        Assert.Equal([new MonthTotal(November, 0, -10000), new MonthTotal(December, 200000, -50000)], months);
        Assert.Null(months[0].SavingsRate);
        Assert.Equal(0.75m, months[1].SavingsRate);
    }

    [Fact]
    public void Letzte_Monate_reichen_ueber_den_Jahreswechsel() =>
        Assert.Equal([new(2025, 12, 1), new(2026, 1, 1)], Statistics.LastMonths(new DateOnly(2026, 1, 31), 2));

    [Fact]
    public void Gegenseiten_nach_Groesse_unabhaengig_von_der_Schreibweise()
    {
        Entry[] entries =
        [
            Item(-1000, "2026-12-01", "Bäcker"),
            Item(-3000, "2026-11-02", "SUPERMARKT"),
            Item(-4000, "2026-12-02", "Supermarkt"),
            Item(9000, "2026-12-02", "Arbeitgeber"),
        ];

        var partners = Statistics.ByPartner(entries, Months, "EUR", EntryKind.Expense);

        Assert.Equal([("SUPERMARKT", 2, -7000L), ("Bäcker", 1, -1000L)], partners.Select(p => (p.Name, p.Count, p.SumMinor)));
        Assert.Equal(-3000, partners[0].ByMonth[November]);
        Assert.Equal(-4000, partners[0].ByMonth[December]);
    }

    [Fact]
    public void Kategorien_mit_eigener_Zeile_fuer_den_Rest()
    {
        var food = new AssignedCategory(new Category(1, "Lebensmittel"));
        Entry[] entries =
        [
            Item(-1000, "2026-12-01", "Bäcker") with { Category = food },
            Item(-3000, "2026-11-02") with { Category = food },
            Item(-500, "2026-12-02", "Kino"),
        ];

        var categories = Statistics.ByCategory(entries, Months, "EUR", EntryKind.Expense, "Ohne Kategorie");

        Assert.Equal([("Lebensmittel", 2, -4000L), ("Ohne Kategorie", 1, -500L)], categories.Select(c => (c.Name, c.Count, c.SumMinor)));
    }

    [Fact]
    public void Filter_nach_Kategorie()
    {
        var food = Item(-1000, "2026-12-01") with { Category = new AssignedCategory(new Category(1, "Lebensmittel")) };
        var open = Item(-1000, "2026-12-01");
        var transfer = Item(-1000, "2026-12-01", transfer: true);

        Assert.Equal([food], new[] { food, open, transfer }.Where(new EntryFilter(CategoryId: 1).Matches));
        Assert.Equal([open], new[] { food, open, transfer }.Where(new EntryFilter(Uncategorized: true).Matches));
    }

    [Fact]
    public void Saldo_wird_vom_letzten_Stand_zurueckgerechnet()
    {
        Entry[] entries = [Item(-500, "2026-12-24"), Item(2000, "2026-12-22"), Item(-100, "2026-12-24", status: "PDNG")];

        var points = Statistics.BalanceHistory([With(Own, 10000)], entries, "EUR", new(2026, 1, 1), Today);

        Assert.Equal([new(new(2026, 12, 22), 10500), new(new(2026, 12, 23), 10500), new(Today, 10000)], points);
    }

    [Fact]
    public void Saldoverlauf_beginnt_erst_wenn_jedes_Konto_Umsaetze_hat()
    {
        Entry[] entries = [Item(-500, "2026-11-01"), Item(-100, "2026-12-23", account: Joint)];

        var points = Statistics.BalanceHistory([With(Own, 10000), With(Joint, 5000)], entries, "EUR", new(2026, 1, 1), Today);

        Assert.Equal([new(new(2026, 12, 23), 15000), new(Today, 15000)], points);
    }

    [Fact]
    public void Buchung_mit_kuenftigem_Datum_zaehlt_heute_noch_nicht()
    {
        Entry[] entries = [Item(-500, "2026-12-24"), Item(-1000, "2026-12-27")];

        Assert.Equal([new(Today, 11000)], Statistics.BalanceHistory([With(Own, 10000)], entries, "EUR", new(2026, 1, 1), Today));
    }

    [Theory]
    [InlineData("cafe", true)]
    [InlineData("CAFÉ demo", true)]
    [InlineData("frühstück", true)]
    [InlineData("cafe strom", false)]
    public void Suche_ignoriert_Akzente_und_Reihenfolge(string search, bool found) =>
        Assert.Equal(found, new EntryFilter(search).Matches(Item(-350, "2026-12-01", "Demo Café", text: "Frühstück")));

    [Fact]
    public void Filter_nach_Zeitraum_Betrag_und_Art()
    {
        var entry = Item(-5000, "2026-12-10");

        Assert.True(new EntryFilter(From: new(2026, 12, 10), To: new(2026, 12, 10), MinMinor: 5000, MaxMinor: 5000).Matches(entry));
        Assert.False(new EntryFilter(From: new(2026, 12, 11)).Matches(entry));
        Assert.False(new EntryFilter(To: new(2026, 12, 9)).Matches(entry));
        Assert.False(new EntryFilter(MinMinor: 5001).Matches(entry));
        Assert.False(new EntryFilter(Kind: EntryKind.Income).Matches(entry));
        Assert.False(new EntryFilter(AccountId: 2).Matches(entry));
        Assert.False(new EntryFilter(PendingOnly: true).Matches(entry));
        Assert.True(new EntryFilter(From: new(2026, 12, 11)).Matches(Item(-100, null, status: "PDNG")));
    }

    [Fact]
    public void Ueberweisung_im_Haushalt_ist_auch_in_der_Ansicht_einer_Person_eine_Umbuchung()
    {
        using var database = new TestDatabase();
        using var store = database.OpenStore();
        store.SavePeople([Sample.Anna, Sample.Ben]);
        Link("app-anna", "hash-1", "AT611904300234573201");
        Link("app-ben", "hash-2", "DE89370400440532013000");
        var anna = store.GetAccounts().Single(a => a.Owners.Contains("Anna"));
        store.SaveFetch(anna.Id, Sample.Now, null, [Sample.Balance("100.00")],
        [
            Sample.Booked("30.00", "2026-12-01", "R1") with
            {
                CreditorAccount = new AccountIdentification("DE89 3704 0044 0532 0130 00"),
            },
            Sample.Booked("20.00", "2026-12-02", "R2"),
        ]);

        var household = Household.Load(store, "anna");

        Assert.Equal(anna.Id, Assert.Single(household.Accounts).Account.Id);
        Assert.Equal([EntryKind.Expense, EntryKind.Transfer], household.Entries.Select(e => e.Kind));

        void Link(string application, string hash, string iban)
        {
            store.SavePendingAuthorization(new PendingAuthorization(hash, new Aspsp("Testbank", "AT"), application));
            store.SaveSession(Sample.Session("uid-" + hash, "session-" + hash) with
            {
                Accounts = [new BankAccount("uid-" + hash, hash, "EUR", "Konto", new AccountIdentification(iban))],
            }, hash);
        }
    }
}
