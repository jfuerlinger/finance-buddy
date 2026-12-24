using FinanceBuddy.Web;

namespace FinanceBuddy.Banking.Tests;

public sealed class FormatTests
{
    [Theory]
    [InlineData(-123456, "EUR", "−1.234,56\u00a0€")]
    [InlineData(5, "EUR", "0,05\u00a0€")]
    [InlineData(1500, "JPY", "1.500\u00a0JPY")]
    public void Betrag_in_oesterreichischer_Schreibweise(long minor, string currency, string expected) =>
        Assert.Equal(expected, Format.Amount(minor, currency));

    [Theory]
    [InlineData("12,5", 1250L)]
    [InlineData("12.50", 1250L)]
    [InlineData(" 7 ", 700L)]
    [InlineData("-7", null)]
    [InlineData("viel", null)]
    [InlineData("99999999999999999999", null)]
    [InlineData(null, null)]
    public void Eingetippter_Betrag(string? text, long? expected) => Assert.Equal(expected, Format.ParseAmount(text, "EUR"));

    [Theory]
    [InlineData(-49, "0")]
    [InlineData(-50, "−1")]
    [InlineData(123456, "1.235")]
    public void Gerundet_ohne_negative_Null(long minor, string expected) => Assert.Equal(expected, Format.Rounded(minor, "EUR"));

    [Fact]
    public void Jaenner_statt_Januar() => Assert.Equal("Jänner 2026", Format.Month(new DateOnly(2026, 1, 1)));

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 3625301)]
    [InlineData(-302700, 503000)]
    [InlineData(-5, -1)]
    [InlineData(0, 99_999_999_999)]
    public void Achse_umfasst_alle_Werte(long lowest, long highest)
    {
        var scale = Scale.Around(lowest, highest);

        Assert.True(scale.Min <= lowest && scale.Max >= highest && scale.Max > scale.Min);
        Assert.InRange(scale.Ticks.Count, 2, 7);
        Assert.Equal(scale.Min, scale.Ticks[0]);
        Assert.Equal(scale.Max, scale.Ticks[^1]);
        Assert.Equal(0, scale.Top(scale.Max));
    }
}
