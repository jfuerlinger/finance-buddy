using FinanceBuddy.Banking.Analysis;

namespace FinanceBuddy.Banking.Tests;

public sealed class CategoryStoreTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly BankingStore _store;
    private readonly long _account;

    public CategoryStoreTests()
    {
        _store = _database.OpenStore();
        _store.SavePeople([Sample.Anna, Sample.Ben]);
        _store.SavePendingAuthorization(new PendingAuthorization("state", new Aspsp("Testbank", "AT"), "app-anna"));
        _store.SaveSession(Sample.Session(), "state");
        _account = Assert.Single(_store.GetAccounts()).Id;
    }

    public void Dispose()
    {
        _store.Dispose();
        _database.Dispose();
    }

    private void Fetch(params Transaction[] transactions) =>
        _store.SaveFetch(_account, Sample.Now, new DateOnly(2026, 12, 1), [], transactions);

    private static Transaction Item(string reference, string partner, string date = "2026-12-05") =>
        Sample.Booked("10.00", date, reference) with { Creditor = new Party(partner) };

    private long Id(string name) => _store.GetCategories().Single(c => c.Name == name).Id;

    private IEnumerable<(string Partner, string? Category, bool? Automatic)> Assigned() =>
        Household.Load(_store).Entries.OrderBy(e => e.Id).Select(e => (e.Partner, e.Category?.Category.Name, e.Category?.IsAutomatic));

    private long Entry(string partner) => Household.Load(_store).Entries.First(e => e.Partner == partner).Id;

    [Fact]
    public void Gewaehlte_Kategorie_gilt_auch_fuer_aehnliche_und_kuenftige_Umsaetze()
    {
        // Was ein Wort aussagt, zeigt erst der Vergleich mit anderen Gegenseiten.
        Transaction[] known =
        [
            Item("1", "Billa 1 Linz"), Item("2", "Billa 2 Wels"), Item("3", "Kino Linz"), Item("4", "Apotheke Wels"),
            Item("5", "Stadtwerke"), Item("6", "Bäckerei Muster"), Item("7", "Buchladen Linz"), Item("8", "Tankstelle Wels"),
        ];
        Fetch(known);
        _store.SetCategory(Entry("Billa 1 Linz"), Id("Lebensmittel"), Sample.Now);

        Fetch([.. known, Item("9", "Billa 3 Traun")]);

        Assert.Equal(
            [("Billa 1 Linz", "Lebensmittel", false), ("Billa 2 Wels", "Lebensmittel", true), ("Billa 3 Traun", "Lebensmittel", true)],
            Assigned().Where(a => a.Category is not null));
    }

    [Fact]
    public void Zuruecknehmen_vergisst_das_Beispiel()
    {
        Fetch(Item("1", "Billa"), Item("2", "Billa"));
        _store.SetCategory(Entry("Billa"), Id("Lebensmittel"), Sample.Now);

        _store.SetCategory(Entry("Billa"), null, Sample.Now);

        Assert.All(Assigned(), a => Assert.Null(a.Category));
    }

    [Fact]
    public void Endgueltige_Buchung_uebernimmt_die_Kategorie_der_Autorisierung()
    {
        Fetch(Item("alt", "Billa"));
        _store.SetCategory(Entry("Billa"), Id("Lebensmittel"), Sample.Now);

        Fetch(Item("neu", "Billa"));

        Assert.Equal([("Billa", "Lebensmittel", true)], Assigned());
    }

    [Fact]
    public void Vorgemerkte_und_unbekannte_Umsaetze_lassen_sich_nicht_zuordnen()
    {
        Fetch(Sample.Pending("5.00", "2026-12-05"));
        _store.SetCategory(Household.Load(_store).Entries.Single().Id, Id("Lebensmittel"), Sample.Now);
        _store.SetCategory(999, Id("Lebensmittel"), Sample.Now);

        Assert.Empty(_store.GetCategoryDecisions());
    }

    [Fact]
    public void Namen_sind_eindeutig_ohne_Gross_und_Kleinschreibung()
    {
        Assert.True(_store.AddCategory("Garten"));
        Assert.False(_store.AddCategory("GARTEN"));
        Assert.False(_store.RenameCategory(Id("Garten"), "wohnen"));
        Assert.True(_store.RenameCategory(Id("Garten"), "garten"));
    }

    [Fact]
    public void Geloeschte_Kategorie_verschwindet_von_allen_Umsaetzen()
    {
        Fetch(Item("1", "Billa"), Item("2", "Billa"));
        _store.SetCategory(Entry("Billa"), Id("Lebensmittel"), Sample.Now);

        _store.DeleteCategory(Id("Lebensmittel"));

        Assert.All(Assigned(), a => Assert.Null(a.Category));
        Assert.DoesNotContain(_store.GetCategories(), c => c.Name == "Lebensmittel");
    }
}
