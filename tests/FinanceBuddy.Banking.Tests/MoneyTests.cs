namespace FinanceBuddy.Banking.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData("12.34", "EUR", 1234)]
    [InlineData("12.3", "EUR", 1230)]
    [InlineData("12", "EUR", 1200)]
    [InlineData("-0.05", "EUR", -5)]
    [InlineData("12.3400", "EUR", 1234)]
    [InlineData("500", "JPY", 500)]
    [InlineData("1.234", "KWD", 1234)]
    public void Betrag_wird_exakt_in_die_kleinste_Einheit_umgerechnet(string value, string currency, long expected) =>
        Assert.Equal(expected, Money.ToMinorUnits(new Amount(currency, value)));

    [Theory]
    [InlineData("1.005")]
    [InlineData("1,50")]
    [InlineData("abc")]
    public void Unklarer_Betrag_wird_abgelehnt_statt_gerundet(string value) =>
        Assert.Throws<FormatException>(() => Money.ToMinorUnits(new Amount("EUR", value)));

    [Theory]
    [InlineData("DBIT", -1000)]
    [InlineData("CRDT", 1000)]
    public void Richtung_bestimmt_das_Vorzeichen(string direction, long expected) =>
        Assert.Equal(expected, Money.ToSignedMinorUnits(Sample.Booked("10.00", "2026-12-01", direction: direction)));

    [Fact]
    public void Unbekannte_Richtung_wird_abgelehnt() =>
        Assert.Throws<FormatException>(() => Money.ToSignedMinorUnits(Sample.Booked("10.00", "2026-12-01", direction: "XXXX")));

    [Theory]
    [InlineData(-123456, "EUR", "-1234.56 EUR")]
    [InlineData(500, "JPY", "500 JPY")]
    public void Betrag_wird_lesbar_ausgegeben(long minor, string currency, string expected) =>
        Assert.Equal(expected, Money.Format(minor, currency));
}
