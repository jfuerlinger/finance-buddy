using FinanceBuddy.Banking.Categories;
using Npgsql;

namespace FinanceBuddy.Banking;

public sealed partial class BankingStore
{
    public IReadOnlyList<Category> GetCategories()
    {
        using var connection = Open();
        return [.. Query(connection, "SELECT id, name FROM categories", row => new Category(row.GetInt64(0), row.GetString(1)))
            .OrderBy(c => c.Name, StringComparer.InvariantCultureIgnoreCase)];
    }

    /// <returns>Falsch, wenn es den Namen schon gibt.</returns>
    public bool AddCategory(string name) => SaveName("INSERT INTO categories (name) VALUES (@name)", ("@name", name));

    /// <returns>Falsch, wenn eine andere Kategorie schon so heißt.</returns>
    public bool RenameCategory(long id, string name) =>
        SaveName("UPDATE categories SET name = @name WHERE id = @id", ("@name", name), ("@id", id));

    /// <summary>Löscht eine Kategorie samt den selbst getroffenen Zuordnungen zu ihr.</summary>
    public void DeleteCategory(long id)
    {
        using var connection = Open();
        Execute(connection, "DELETE FROM categories WHERE id = @id", ("@id", id));
    }

    /// <summary>Merkt sich die selbst gewählte Kategorie eines gebuchten Umsatzes. Ohne Kategorie gilt wieder die gelernte.</summary>
    /// <remarks>Vorgemerkte Umsätze entstehen bei jedem Abruf neu, eine Zuordnung ginge dabei verloren.</remarks>
    public void SetCategory(long transactionId, long? categoryId, DateTimeOffset at)
    {
        using var connection = Open();
        if (categoryId is null)
            Execute(connection, "DELETE FROM category_decisions WHERE transaction_id = @transaction", ("@transaction", transactionId));
        else
            // Umsatz und Kategorie kommen aus dem Browser und können inzwischen fehlen.
            Execute(connection, """
                INSERT INTO category_decisions (transaction_id, category_id, decided_at)
                SELECT t.id, c.id, @at FROM transactions t, categories c
                WHERE t.id = @transaction AND t.status = @booked AND c.id = @category
                ON CONFLICT (transaction_id) DO UPDATE SET category_id = excluded.category_id, decided_at = excluded.decided_at
                """, ("@transaction", transactionId), ("@category", categoryId), ("@booked", Booked), ("@at", at));
    }

    /// <summary>
    /// Alle selbst gewählten Kategorien. Auch ausgeblendete Umsätze zählen, damit die endgültige Buchung einer Kartenzahlung
    /// die Kategorie ihrer Autorisierung übernimmt.
    /// </summary>
    public IReadOnlyList<CategoryDecision> GetCategoryDecisions()
    {
        using var connection = Open();
        return Query(connection, $"""
            SELECT {TransactionColumns}, id, category_id, decided_at
            FROM category_decisions JOIN transactions ON transactions.id = transaction_id
            """,
            row => new CategoryDecision(row.GetInt64(11), ReadTransaction(row), row.GetInt64(12), Time(row, 13)));
    }

    private bool SaveName(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        try
        {
            Execute(connection, sql, parameters);
            return true;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }
}
