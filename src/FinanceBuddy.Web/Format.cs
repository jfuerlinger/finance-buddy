using System.Globalization;
using FinanceBuddy.Banking;

namespace FinanceBuddy.Web;

/// <summary>Zahlen und Tage in österreichischer Schreibweise, unabhängig von der Einstellung des Servers. Ohne Tausendertrennung, wie im Design-System.</summary>
public static class Format
{
    private static readonly CultureInfo Culture = CreateCulture();

    /// <summary>Betrag mit Währung, zum Beispiel „−1234,56 €“.</summary>
    public static string Amount(long minorUnits, string currency, bool plus = false) =>
        (plus && minorUnits > 0 ? "+" : "")
        + Money.ToMajorUnits(minorUnits, currency).ToString("F" + Money.DecimalsOf(currency), Culture)
        + "\u00a0" + (currency == "EUR" ? "€" : currency);

    /// <summary>Liest einen eingetippten Betrag. Komma und Punkt gelten beide als Dezimalzeichen, Unlesbares schränkt nicht ein.</summary>
    public static long? ParseAmount(string? text, string currency) =>
        decimal.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            && value < 1_000_000_000
            ? (long)(value * (decimal)Math.Pow(10, Money.DecimalsOf(currency)))
            : null;

    /// <summary>Betrag ohne Nachkommastellen und Währung, für Achsen und dichte Tabellen.</summary>
    public static string Rounded(long minorUnits, string currency) =>
        decimal.Round(Money.ToMajorUnits(minorUnits, currency), MidpointRounding.AwayFromZero) is var value and not 0
            ? value.ToString("F0", Culture)
            : "0";

    /// <summary>Stückzahl mit höchstens acht Nachkommastellen, wie bei Kryptowerten üblich.</summary>
    public static string Quantity(decimal quantity) => quantity.ToString("0.########", Culture);

    public static string Percent(decimal? share) => share is { } value ? value.ToString("P0", Culture) : "–";

    public static string Count(int count, string one, string many) => $"{count.ToString(Culture)} {(count == 1 ? one : many)}";

    public static string Day(DateOnly? day) => day?.ToString("dd.MM.yyyy", Culture) ?? "–";

    public static string ShortMonth(DateOnly month) => month.ToString("MMM", Culture).TrimEnd('.');

    public static string Month(DateOnly month) => month.ToString("MMMM yyyy", Culture);

    public static string Time(DateTimeOffset time) => PageState.ToLocal(time).ToString("dd.MM.yyyy, HH:mm", Culture);

    /// <summary>IBANs in Vierergruppen, andere Kennungen unverändert.</summary>
    public static string Iban(string iban) =>
        iban.Length > 14 && char.IsLetter(iban[0]) && char.IsLetter(iban[1]) && iban.All(char.IsLetterOrDigit)
            ? string.Join(' ', iban.Chunk(4).Select(part => new string(part)))
            : iban;

    /// <summary>Wert für <c>style</c>-Attribute, immer mit Punkt.</summary>
    public static string Css(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static CultureInfo CreateCulture()
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("de-AT").Clone();
        culture.NumberFormat.NegativeSign = "−";
        return CultureInfo.ReadOnly(culture);
    }
}
