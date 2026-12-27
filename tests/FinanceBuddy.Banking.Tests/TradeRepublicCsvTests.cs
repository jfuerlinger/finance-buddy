using FinanceBuddy.Banking.Depots;

namespace FinanceBuddy.Banking.Tests;

public class TradeRepublicCsvTests
{
    private const string Header =
        "datetime,date,account_type,category,type,asset_class,name,symbol,shares,price,amount,fee,tax,currency,original_amount,original_currency,fx_rate,description,transaction_id,counterparty_name,counterparty_iban,payment_reference,mcc_code";

    internal static string Csv(params string[] rows) => string.Join('\n', rows.Prepend(Header)) + "\n";

    internal static string Row(
        string id, string category, string type, string assetClass = "", string name = "", string symbol = "", string shares = "",
        string price = "", string amount = "", string fee = "", string tax = "", string account = "DEFAULT") =>
        string.Join(',', new[]
        {
            "2026-11-03T09:14:22.512Z", "2026-11-03", account, category, type, assetClass, name, symbol, shares, price, amount, fee, tax,
            "EUR", "", "", "", $"Text, mit \"\"Komma\"\" {id}", id, "", "", "", "",
        }.Select(field => $"\"{field}\""));

    internal static readonly string Buy = Row("t1", "TRADING", "BUY", "STOCK", "Demo AG", "US0378331005", "0.5000000000", "245.1000000000", "-122.55", "-1.00");

    [Fact]
    public void Kauf_Verkauf_und_Dividende_kommen_mit_dem_tatsaechlich_gezahlten_Betrag()
    {
        var export = TradeRepublicCsv.Read(Csv(
            Buy,
            Row("t2", "TRADING", "SELL", "CRYPTO", "Bitcoin", "BTC", "-0.0100000000", "50000", "500.000000", "-1.00", "-10.00"),
            Row("t3", "CASH", "DIVIDEND", "STOCK", "Demo AG", "US0378331005", "12.0000000000", "", "2.870000", "", "-0.76")));

        var apple = new Security("US0378331005", "Demo AG", null, "US0378331005", "STOCK");
        var day = new DateOnly(2026, 11, 3);
        Assert.Equal(
        [
            new DepotEntry("t1", day, "BUY", apple, 0.5m, 245.1m, "EUR", -12355, 100, null, "Text, mit \"Komma\" t1"),
            new DepotEntry("t2", day, "SELL", new Security("BTC", "Bitcoin", "BTC", null, "CRYPTO"), 0.01m, 50000m, "EUR", 48900, 100, 1000, "Text, mit \"Komma\" t2"),
            new DepotEntry("t3", day, "DIVIDEND", apple, 12m, null, "EUR", 211, null, 76, "Text, mit \"Komma\" t3"),
        ], export.Entries);
    }

    [Fact]
    public void Korrigierte_Dividende_ergibt_in_Summe_nur_die_neue_Abrechnung()
    {
        string Dividend(string id, string amount, string tax) =>
            Row(id, "CASH", "DIVIDEND", "STOCK", "Demo AG", "US0378331005", "10", "", amount, "", tax);

        var export = TradeRepublicCsv.Read(Csv(Dividend("alt", "29.58", "-7.56"), Dividend("storno", "-29.58", "7.56"), Dividend("neu", "29.58", "-7.80")));

        Assert.Equal(2178, export.Entries.Sum(e => e.AmountMinor));
    }

    [Fact]
    public void Zahlungen_ohne_Bezug_zum_Depot_werden_gezaehlt_statt_uebernommen()
    {
        var export = TradeRepublicCsv.Read(Csv(
            Buy, Row("c1", "CASH", "CARD_TRANSACTION", name: "BAECKEREI", amount: "-6.40"), Row("c2", "CASH", "CARD_TRANSACTION", amount: "-1"),
            Row("c3", "CASH", "TRANSFER_IN", amount: "100"), Row("c4", "CASH", "EARNINGS", "FUND", "Demo Fonds", "IE00B4L5Y983", "1", "", "0", "", "0")
                .Replace("EARNINGS", "SEC_ACCOUNT")));

        Assert.Single(export.Entries);
        Assert.Equal(new Dictionary<string, int> { ["CARD_TRANSACTION"] = 2, ["SEC_ACCOUNT"] = 1, ["TRANSFER_IN"] = 1 }, export.Skipped);
    }

    [Fact]
    public void Split_aendert_nur_die_Stueckzahl()
    {
        var entry = Assert.Single(TradeRepublicCsv.Read(Csv(Row("s", "CORPORATE_ACTION", "SPLIT", "STOCK", "Demo AG", "US0378331005", "9.0"))).Entries);

        Assert.Equal(("TRANSFER_IN", 9m, 0L), (entry.Kind, entry.Quantity, entry.AmountMinor));
    }

    [Fact]
    public void Aeltere_Dateien_mit_Strichpunkt_und_BOM_sind_lesbar()
    {
        var old = "\uFEFFdate;account_type;category;type;asset_class;name;symbol;shares;price;amount;fee;tax;currency;transaction_id;description\r\n"
            + "2021-09-08;DEFAULT;TRADING;SELL;STOCK;Demo AS;NO0010890304;-35.0000000000;2.315000;81.03;-1.00;;EUR;t9;SELL\r\n";

        Assert.Equal(8003, Assert.Single(TradeRepublicCsv.Read(old).Entries).AmountMinor);
    }

    [Theory]
    [InlineData("a,b\n1,2\n", "Spalten")]
    [InlineData("", "Spalten")]
    public void Fremde_Dateien_werden_erkannt(string csv, string expected) =>
        Assert.Contains(expected, Assert.Throws<InputException>(() => TradeRepublicCsv.Read(csv)).Message);

    [Fact]
    public void Unklare_Zeilen_brechen_mit_Zeilennummer_ab()
    {
        Assert.Contains("Zeile 3", Fails(Buy, Row("x", "TRADING", "SHORT", "STOCK", "Demo", "US0378331005", "1")));
        Assert.Contains("Zeile 2", Fails(Row("x", "TRADING", "BUY", "STOCK", "Demo", "US0378331005", "1,5", "1", "-1")));
        Assert.Contains("mehrfach", Fails(Buy, Buy.Replace("-122.55", "-99")));

        static string Fails(params string[] rows) => Assert.Throws<InputException>(() => TradeRepublicCsv.Read(Csv(rows))).Message;
    }

    [Theory]
    [InlineData("US0378331005", true)]
    [InlineData("AT0000652011", true)]
    [InlineData("US0378331006", false)]
    [InlineData("US03783310O5", false)]
    [InlineData("BTC", false)]
    public void Pruefziffer_der_ISIN(string isin, bool valid) => Assert.Equal(valid, DepotImport.IsIsin(isin));
}
