using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using NpgsqlTypes;

namespace FinanceBuddy.Banking;

/// <summary>
/// Übernimmt die SQLite-Datei aus der Zeit vor Postgres. Banken liefern alte Umsätze später oft nicht mehr, deshalb zählt jede Zeile.
/// </summary>
internal static class SqliteImport
{
    // Reihenfolge nach Fremdschlüsseln.
    private static readonly string[] Tables =
        ["people", "connections", "accounts", "account_owners", "balances", "transactions", "fetch_attempts"];

    private static readonly string[] TablesWithId = ["people", "connections", "accounts", "transactions"];

    /// <returns>Anzahl der Umsätze oder null, wenn die Datei fehlt oder kein Konto enthält.</returns>
    public static int? Run(NpgsqlConnection target, NpgsqlTransaction transaction, string path)
    {
        if (!File.Exists(path))
            return null;

        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        source.Open();
        if (ReadRows(source, "accounts").Count == 0)
            return null;

        // Ohne Konten stehen hier höchstens eingerichtete Personen und abgebrochene Freigaben.
        Execute(target, transaction, "DELETE FROM connections; DELETE FROM people");

        var transactions = 0;
        foreach (var table in Tables)
        {
            var rows = ReadRows(source, table);
            foreach (var row in rows)
                Insert(target, transaction, table, row);
            if (table == "transactions")
                transactions = rows.Count;
        }

        // Die Zeilen behalten ihre id, neue Zeilen müssen dahinter weiterzählen.
        foreach (var table in TablesWithId)
            Execute(target, transaction,
                $"SELECT setval(pg_get_serial_sequence('{table}', 'id'), (SELECT coalesce(max(id), 0) + 1 FROM {table}), false)");
        return transactions;
    }

    /// <summary>Ältere Dateien kennen noch nicht alle Tabellen und Spalten.</summary>
    private static List<Dictionary<string, string?>> ReadRows(SqliteConnection source, string table)
    {
        using var command = source.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = $table";
        command.Parameters.AddWithValue("$table", table);
        if ((long)command.ExecuteScalar()! == 0)
            return [];

        command.CommandText = $"SELECT * FROM {table}";
        using var reader = command.ExecuteReader();
        var rows = new List<Dictionary<string, string?>>();
        while (reader.Read())
            rows.Add(Enumerable.Range(0, reader.FieldCount).ToDictionary(reader.GetName,
                i => reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)));
        return rows;
    }

    private static void Insert(NpgsqlConnection target, NpgsqlTransaction transaction, string table, Dictionary<string, string?> row)
    {
        using var command = new NpgsqlCommand(
            $"INSERT INTO {table} ({string.Join(", ", row.Keys)}) VALUES ({string.Join(", ", row.Keys.Select(name => "@" + name))})",
            target, transaction);
        // Als Text ohne Typ gesendet, wandelt Postgres jeden Wert in den Typ der Spalte um oder lehnt ihn ab.
        foreach (var (name, value) in row)
            command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Unknown) { Value = (object?)value ?? DBNull.Value });
        command.ExecuteNonQuery();
    }

    private static void Execute(NpgsqlConnection target, NpgsqlTransaction transaction, string sql)
    {
        using var command = new NpgsqlCommand(sql, target, transaction);
        command.ExecuteNonQuery();
    }
}
