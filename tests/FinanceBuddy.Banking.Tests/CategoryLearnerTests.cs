using FinanceBuddy.Banking.Categories;

namespace FinanceBuddy.Banking.Tests;

public sealed class CategoryLearnerTests
{
    private const long Food = 1, Fun = 2, Home = 3, Gifts = 4;

    private static readonly StoredTransaction[] Usual =
    [
        Item("BILLA DANKT 1234 LINZ"), Item("BILLA DANKT 0077 WELS"), Item("SPAR FIL. 5512 WELS"), Item("HOFER DANKT LINZ"),
        Item("Kino Wels GmbH"), Item("Bäckerei Muster"), Item("Stadtwerke Wels", "Strom"), Item("Apotheke Linz"),
    ];

    private int _minute;

    private static StoredTransaction Item(string? partner, string? text = "Kartenzahlung", long cents = -1000, string? iban = null) =>
        new("BOOK", new DateOnly(2026, 12, 1), cents, "EUR", partner, text, CounterpartyAccount: iban);

    private CategoryDecision Decide(StoredTransaction transaction, long category) =>
        new(++_minute, transaction, category, Sample.Now.AddMinutes(_minute));

    private static long? Learn(StoredTransaction transaction, params CategoryDecision[] decisions) =>
        new CategoryLearner(decisions, [.. Usual, transaction]).Suggest(transaction)?.CategoryId;

    [Fact]
    public void Ohne_Beispiele_bleibt_alles_offen() => Assert.Null(Learn(Item("BILLA DANKT 1234 LINZ")));

    [Theory]
    [InlineData("BILLA DANKT 1234 LINZ")]
    [InlineData("Billa dankt 9999 Marchtrenk")]
    [InlineData("BILLA 0815")]
    public void Ein_Beispiel_genuegt_fuer_alle_Filialen(string partner) =>
        Assert.Equal(Food, Learn(Item(partner), Decide(Item("BILLA DANKT 1234 LINZ"), Food)));

    [Theory]
    [InlineData("SPAR FIL. 5512 LINZ")]
    [InlineData("Apotheke Linz")]
    [InlineData("HOFER DANKT LINZ")]
    [InlineData("Kino Wels GmbH")]
    public void Gleicher_Ort_oder_gleiche_Zahlungsart_genuegt_nicht(string partner) =>
        Assert.Null(Learn(Item(partner), Decide(Item("BILLA DANKT 1234 LINZ"), Food)));

    [Fact]
    public void Gleiches_Gegenkonto_zaehlt_auch_bei_anderem_Namen() =>
        Assert.Equal(Home, Learn(
            Item("Hausverwaltung Neu", "Miete Jänner", iban: "AT61 1904 3002 3457 3201"),
            Decide(Item("Immobilien Alt", "Miete Dezember", iban: "AT611904300234573201"), Home)));

    [Fact]
    public void Aehnliche_Namen_mit_verschiedenen_Konten_sind_verschiedene_Personen() =>
        Assert.Null(Learn(
            Item("Maria Muster", iban: "DE89370400440532013000"),
            Decide(Item("Maria Beispiel", iban: "AT611904300234573201"), Gifts)));

    [Fact]
    public void Einnahmen_lernen_nicht_von_Ausgaben() =>
        Assert.Null(Learn(Item("Kino Wels GmbH", cents: 1000), Decide(Item("Kino Wels GmbH"), Fun)));

    [Fact]
    public void Korrektur_gewinnt_bei_Gleichstand() =>
        Assert.Equal(Gifts, Learn(Item("Buchladen"), Decide(Item("Buchladen"), Fun), Decide(Item("Buchladen"), Gifts)));

    [Fact]
    public void Eine_Ausnahme_kippt_eine_gefestigte_Zuordnung_nicht() =>
        Assert.Equal(Food, Learn(Item("Buchladen"),
            Decide(Item("Buchladen"), Food), Decide(Item("Buchladen"), Food), Decide(Item("Buchladen"), Food), Decide(Item("Buchladen"), Gifts)));

    [Fact]
    public void Neue_Gewohnheit_setzt_sich_nach_drei_Korrekturen_durch()
    {
        var old = Enumerable.Range(0, 20).Select(_ => Decide(Item("Buchladen"), Food)).ToList();
        var corrections = Enumerable.Range(0, 3).Select(_ => Decide(Item("Buchladen"), Gifts));

        Assert.Equal(Gifts, Learn(Item("Buchladen"), [.. old, .. corrections]));
    }

    [Fact]
    public void Buchungstext_unterscheidet_Umsaetze_derselben_Gegenseite()
    {
        CategoryDecision[] decisions = [Decide(Item("Gemeinde", "Kindergarten"), Fun), Decide(Item("Gemeinde", "Wasser Kanal"), Home)];

        Assert.Equal(Fun, Learn(Item("Gemeinde", "Kindergarten"), decisions));
        Assert.Equal(Home, Learn(Item("Gemeinde", "Wasser Kanal"), decisions));
    }

    [Fact]
    public void Hinter_einem_Zahlungsdienst_zaehlt_nur_der_Haendler()
    {
        var spotify = Item("PayPal Europe S.a.r.l.", "1001 Ihr Einkauf bei Spotify");
        var shoes = Item("PayPal Europe S.a.r.l.", "1002 Ihr Einkauf bei Schuhhaus");
        var learner = new CategoryLearner([Decide(spotify, Fun)], [.. Usual, spotify, shoes]);

        Assert.Equal(Fun, learner.Suggest(Item("PayPal Europe S.a.r.l.", "1003 Ihr Einkauf bei Spotify"))?.CategoryId);
        Assert.Null(learner.Suggest(shoes));
    }

    [Fact]
    public void Fehlende_Angaben_passen_zu_nichts()
    {
        Assert.Null(Learn(Item(null, null), Decide(Item(null, null), Food)));
        Assert.Null(Learn(Item("Kino Wels GmbH"), Decide(Item(null, null), Food)));
    }
}
