using System.Globalization;

namespace FinanceBuddy.Banking;

/// <summary>Rechnet Beträge exakt in ganze kleinste Einheiten um (bei Euro: Cent).</summary>
public static class Money
{
    // ISO 4217: Währungen, die nicht zwei Nachkommastellen haben.
    private static readonly Dictionary<string, int> UnusualDecimals = new()
    {
        ["BIF"] = 0, ["CLP"] = 0, ["DJF"] = 0, ["GNF"] = 0, ["ISK"] = 0, ["JPY"] = 0, ["KMF"] = 0, ["KRW"] = 0,
        ["PYG"] = 0, ["RWF"] = 0, ["UGX"] = 0, ["VND"] = 0, ["VUV"] = 0, ["XAF"] = 0, ["XOF"] = 0, ["XPF"] = 0,
        ["BHD"] = 3, ["IQD"] = 3, ["JOD"] = 3, ["KWD"] = 3, ["LYD"] = 3, ["OMR"] = 3, ["TND"] = 3,
    };

    public static int DecimalsOf(string currency) => UnusualDecimals.GetValueOrDefault(currency, 2);

    private static decimal Factor(string currency) => DecimalsOf(currency) switch { 0 => 1m, 3 => 1000m, _ => 100m };

    public static long ToMinorUnits(Amount amount)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        if (!decimal.TryParse(amount.Value, style, CultureInfo.InvariantCulture, out var value))
            throw new FormatException($"Der Betrag ist keine gültige Zahl ({amount.Currency}).");

        var minor = value * Factor(amount.Currency);
        if (minor != decimal.Truncate(minor))
            throw new FormatException($"Der Betrag hat zu viele Nachkommastellen für {amount.Currency}.");

        return (long)minor;
    }

    /// <summary>Ausgaben sind negativ, Eingänge positiv.</summary>
    public static long ToSignedMinorUnits(Transaction transaction)
    {
        var magnitude = Math.Abs(ToMinorUnits(transaction.TransactionAmount));
        return transaction.CreditDebitIndicator switch
        {
            "DBIT" => -magnitude,
            "CRDT" => magnitude,
            var other => throw new FormatException($"Unbekannte Buchungsrichtung '{other}'."),
        };
    }

    /// <summary>Betrag in der Währung selbst, bei Euro also in Euro statt Cent.</summary>
    public static decimal ToMajorUnits(long minorUnits, string currency) => minorUnits / Factor(currency);

    public static string Format(long minorUnits, string currency) =>
        ToMajorUnits(minorUnits, currency).ToString("F" + DecimalsOf(currency), CultureInfo.InvariantCulture) + " " + currency;
}
