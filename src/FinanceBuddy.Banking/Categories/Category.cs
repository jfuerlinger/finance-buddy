namespace FinanceBuddy.Banking.Categories;

public sealed record Category(long Id, string Name);

/// <summary>Von einer Person getroffene Zuordnung. Aus diesen Beispielen lernt Finance Buddy.</summary>
public sealed record CategoryDecision(long TransactionId, StoredTransaction Transaction, long CategoryId, DateTimeOffset DecidedAt);

/// <summary>Kategorie eines Umsatzes, von einer Person gewählt oder gelernt.</summary>
/// <param name="LearnedFrom">Das Beispiel, von dem die Kategorie stammt, leer bei einer selbst gewählten.</param>
public sealed record AssignedCategory(Category Category, CategoryDecision? LearnedFrom = null)
{
    public bool IsAutomatic => LearnedFrom is not null;
}
