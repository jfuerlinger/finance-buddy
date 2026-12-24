using System.Text.Json.Serialization;

namespace FinanceBuddy.Banking;

// Nur die Felder der Enable-Banking-API, die der Abruf braucht. Unbekannte Felder werden ignoriert.
// Feldnamen: https://enablebanking.com/docs/api/reference/

public sealed record Aspsp(string Name, string Country);

public sealed record AspspInfo(string Name, string Country, long MaximumConsentValidity, bool Beta = false);

public sealed record AspspList(IReadOnlyList<AspspInfo> Aspsps);

public sealed record AuthorizationStart(string Url);

public sealed record SessionAccess(DateTimeOffset ValidUntil);

public sealed record AccountIdentification(string? Iban = null, OtherIdentification? Other = null);

/// <summary>Kennung für Konten ohne IBAN.</summary>
public sealed record OtherIdentification(string? Identification = null, string? SchemeName = null);

public sealed record BankTransactionCode(string? Description = null, string? Code = null, string? SubCode = null);

public sealed record BankAccount(
    string? Uid,
    string IdentificationHash,
    string Currency,
    string? Name = null,
    AccountIdentification? AccountId = null);

public sealed record BankSession(
    string SessionId,
    Aspsp Aspsp,
    SessionAccess Access,
    IReadOnlyList<BankAccount> Accounts);

public sealed record Amount(string Currency, [property: JsonPropertyName("amount")] string Value);

public sealed record Balance(string? Name, Amount BalanceAmount, string BalanceType, DateOnly? ReferenceDate = null);

public sealed record BalanceList(IReadOnlyList<Balance> Balances);

public sealed record Party(string? Name = null);

public sealed record Transaction(
    Amount TransactionAmount,
    string CreditDebitIndicator,
    string? Status = null,
    string? EntryReference = null,
    DateOnly? BookingDate = null,
    DateOnly? ValueDate = null,
    DateOnly? TransactionDate = null,
    Party? Creditor = null,
    Party? Debtor = null,
    IReadOnlyList<string>? RemittanceInformation = null,
    AccountIdentification? CreditorAccount = null,
    AccountIdentification? DebtorAccount = null,
    BankTransactionCode? BankTransactionCode = null,
    string? ReferenceNumber = null,
    string? MerchantCategoryCode = null);

public sealed record TransactionPage(IReadOnlyList<Transaction> Transactions, string? ContinuationKey = null);

public enum FetchStrategy
{
    /// <summary>Nur der angefragte Zeitraum, für laufende Abrufe.</summary>
    Default,

    /// <summary>So weit zurück wie möglich, für den ersten Abruf nach der Freigabe.</summary>
    Longest,
}
