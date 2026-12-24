using FinanceBuddy.Web;
using Microsoft.Extensions.Configuration;

namespace FinanceBuddy.Banking.Tests;

public class BankingSettingsTests
{
    private static BankingSettings Read(params (string Key, string Value)[] values) => BankingSettings.From(
        new ConfigurationBuilder().AddInMemoryCollection(
            values.Append((Key: "Storage:Folder", Value: "/daten")).Append((Key: "ConnectionStrings:financebuddy", Value: "Host=db")).ToDictionary(v => v.Key, v => (string?)v.Value)).Build());

    [Fact]
    public void Jede_Person_hat_eigene_Anwendung_und_eigenen_Schluessel()
    {
        var settings = Read(
            ("EnableBanking:People:0:Name", "Anna"), ("EnableBanking:People:0:ApplicationId", "app-anna"),
            ("EnableBanking:People:1:Name", "Ben"), ("EnableBanking:People:1:ApplicationId", "app-ben"),
            ("EnableBanking:People:1:PrivateKeyPath", "/anderswo/ben.pem"));

        Assert.Equal([new("Anna", "app-anna"), new("Ben", "app-ben")], settings.People);
        Assert.Equal(Path.Combine("/daten", "app-anna.pem"), settings.PrivateKeyPaths["app-anna"]);
        Assert.Equal("/anderswo/ben.pem", settings.PrivateKeyPaths["app-ben"]);
    }

    [Fact]
    public void Bisherige_Einstellung_fuer_eine_Person_gilt_weiter()
    {
        var settings = Read(("EnableBanking:ApplicationId", "app-anna"));

        Assert.Equal("app-anna", Assert.Single(settings.People).ApplicationId);
        Assert.Equal(Path.Combine("/daten", "private-key.pem"), settings.PrivateKeyPaths["app-anna"]);
    }

    [Theory]
    [InlineData("Anna", "app-2")]
    [InlineData("anna", "app-2")]
    [InlineData("Ben", "app-1")]
    [InlineData("", "app-2")]
    [InlineData("Ben", "")]
    public void Doppelte_oder_unvollstaendige_Personen_werden_abgelehnt(string name, string applicationId) =>
        Assert.Throws<SettingsException>(() => Read(
            ("EnableBanking:People:0:Name", "Anna"), ("EnableBanking:People:0:ApplicationId", "app-1"),
            ("EnableBanking:People:1:Name", name), ("EnableBanking:People:1:ApplicationId", applicationId)));

    [Fact]
    public void Ohne_Verbindung_zur_Datenbank_sagt_die_Meldung_was_fehlt()
    {
        var error = Assert.Throws<SettingsException>(() => BankingSettings.From(new ConfigurationBuilder().Build()));

        Assert.Contains("ConnectionStrings:financebuddy", error.Message);
    }
}
