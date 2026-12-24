using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace FinanceBuddy.Banking;

/// <summary>Person im Haushalt mit ihrer eigenen Anwendung bei Enable Banking.</summary>
public sealed record PersonSettings(string Name, string ApplicationId);

public sealed record PendingAuthorization(string State, Aspsp Bank, string ApplicationId);

public sealed record StoredAccount(
    long Id, string Uid, string BankName, string? Name, string? Iban, string Currency,
    DateTimeOffset ValidUntil, DateTimeOffset? LastSyncedAt, string? ApplicationId, IReadOnlyList<string> Owners);

public sealed record StoredBalance(string Type, long AmountMinor, string Currency, DateTimeOffset FetchedAt);

public sealed record StoredTransaction(
    string Status, DateOnly? BookingDate, long AmountMinor, string Currency, string? Counterparty, string? Description,
    DateOnly? ValueDate = null, string? CounterpartyAccount = null, string? BankCode = null, string? Reference = null,
    string? MerchantCategory = null);

/// <summary>Speichert Freigaben, Konten, Salden und Umsätze in einer lokalen SQLite-Datei.</summary>
public sealed partial class BankingStore : IDisposable
{
    /// <summary>Status einer gebuchten, also endgültigen Buchung.</summary>
    public const string Booked = "BOOK";

    // Bei jeder Änderung an Schema.sql, die bestehende Datenbanken betrifft, um eins erhöhen.
    private const int SchemaVersion = 1;
    private readonly string _connectionString;

    public BankingStore(string path)
    {
        CreatePrivateFile(path);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString();
        using var connection = Open();
        Migrate(connection, path);
    }

    /// <summary>
    /// Übernimmt die eingerichteten Personen. Erkannt werden sie an ihrer Anwendung, sonst am Namen, damit Umbenennen
    /// und eine neu angelegte Anwendung die Zuordnung der Konten nicht verlieren.
    /// </summary>
    public void SavePeople(IReadOnlyList<PersonSettings> people)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        var ids = new List<long>();
        foreach (var person in people)
        {
            var known = Query(connection, "SELECT id, name, application_id FROM people",
                row => (Id: row.GetInt64(0), Name: row.GetString(1), ApplicationId: row.GetString(2)));
            var match = known.Where(p => p.ApplicationId == person.ApplicationId)
                .Concat(known.Where(p => SameName(p.Name, person.Name) && people.All(other => other.ApplicationId != p.ApplicationId)))
                .Select(p => (long?)p.Id).FirstOrDefault();

            if (match is null)
                Execute(connection, "INSERT INTO people (name, application_id) VALUES ($name, $application)",
                    ("$name", person.Name), ("$application", person.ApplicationId));
            else
                Execute(connection, "UPDATE people SET name = $name, application_id = $application WHERE id = $id",
                    ("$name", person.Name), ("$application", person.ApplicationId), ("$id", match));
            ids.Add(match ?? Query(connection, "SELECT last_insert_rowid()", row => row.GetInt64(0)).Single());
        }

        // Freigaben aus der Zeit vor den Personen gehören der zuerst eingerichteten Person.
        if (ids.Count > 0)
        {
            Execute(connection, """
                INSERT OR IGNORE INTO account_owners (account_id, person_id)
                SELECT a.id, $person FROM accounts a JOIN connections c ON c.id = a.connection_id WHERE c.person_id IS NULL
                """, ("$person", ids[0]));
            Execute(connection, "UPDATE connections SET person_id = $person WHERE person_id IS NULL", ("$person", ids[0]));
        }

        transaction.Commit();
    }

    /// <summary>Namen gelten unabhängig von Groß- und Kleinschreibung als gleich.</summary>
    public static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<PersonSettings> GetPeople()
    {
        using var connection = Open();
        return Query(connection, "SELECT name, application_id FROM people ORDER BY id",
            row => new PersonSettings(row.GetString(0), row.GetString(1)));
    }

    public void SavePendingAuthorization(PendingAuthorization pending)
    {
        using var connection = Open();
        Execute(connection, """
            INSERT INTO connections (state, bank_name, country, person_id)
            VALUES ($state, $bank, $country, (SELECT id FROM people WHERE application_id = $application))
            """,
            ("$application", pending.ApplicationId), ("$state", pending.State), ("$bank", pending.Bank.Name), ("$country", pending.Bank.Country));
    }

    public PendingAuthorization? FindPendingAuthorization(string state)
    {
        using var connection = Open();
        return Query(connection,
            """
            SELECT c.state, c.bank_name, c.country, p.application_id
            FROM connections c JOIN people p ON p.id = c.person_id
            WHERE c.state = $state AND c.session_id IS NULL
            """,
            row => new PendingAuthorization(row.GetString(0), new Aspsp(row.GetString(1), row.GetString(2)), row.GetString(3)),
            ("$state", state)).SingleOrDefault();
    }

    public void SaveSession(BankSession session, string state)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        Execute(connection, "UPDATE connections SET session_id = $session, valid_until = $until WHERE state = $state",
            ("$session", session.SessionId), ("$until", Text(session.Access.ValidUntil)), ("$state", state));

        foreach (var account in session.Accounts.Where(a => a.Uid is not null))
        {
            Execute(connection, """
                INSERT INTO accounts (identification_hash, uid, connection_id, name, iban, currency)
                VALUES ($hash, $uid, (SELECT id FROM connections WHERE state = $state), $name, $iban, $currency)
                ON CONFLICT (identification_hash) DO UPDATE SET
                    uid = excluded.uid, connection_id = excluded.connection_id, name = excluded.name,
                    iban = excluded.iban, currency = excluded.currency
                """,
                ("$hash", account.IdentificationHash), ("$uid", account.Uid), ("$state", state),
                ("$name", account.Name), ("$iban", account.AccountId?.Iban), ("$currency", account.Currency));
            Execute(connection, """
                INSERT OR IGNORE INTO account_owners (account_id, person_id)
                SELECT a.id, c.person_id FROM accounts a JOIN connections c ON c.id = a.connection_id
                WHERE a.identification_hash = $hash AND c.person_id IS NOT NULL
                """, ("$hash", account.IdentificationHash));
        }

        transaction.Commit();
    }

    public IReadOnlyList<StoredAccount> GetAccounts()
    {
        using var connection = Open();
        var owners = Query(connection, """
            SELECT o.account_id, p.name FROM account_owners o JOIN people p ON p.id = o.person_id ORDER BY p.id
            """, row => (AccountId: row.GetInt64(0), Name: row.GetString(1))).ToLookup(o => o.AccountId, o => o.Name);
        return Query(connection, """
            SELECT a.id, a.uid, c.bank_name, a.name, a.iban, a.currency, c.valid_until, a.last_synced_at, p.application_id
            FROM accounts a JOIN connections c ON c.id = a.connection_id LEFT JOIN people p ON p.id = c.person_id
            ORDER BY a.id
            """,
            row => new StoredAccount(
                row.GetInt64(0), row.GetString(1), row.GetString(2), TextOrNull(row, 3), TextOrNull(row, 4), row.GetString(5),
                Time(row.GetString(6)), TextOrNull(row, 7) is { } synced ? Time(synced) : null,
                TextOrNull(row, 8), [.. owners[row.GetInt64(0)]]));
    }

    public void RecordFetchAttempt(long accountId, DateTimeOffset at)
    {
        using var connection = Open();
        Execute(connection, "INSERT INTO fetch_attempts (account_id, attempted_at) VALUES ($account, $at)",
            ("$account", accountId), ("$at", Text(at)));
    }

    public int CountFetchAttemptsSince(long accountId, DateTimeOffset since)
    {
        using var connection = Open();
        return Query(connection,
            "SELECT count(*) FROM fetch_attempts WHERE account_id = $account AND attempted_at >= $since",
            row => row.GetInt32(0), ("$account", accountId), ("$since", Text(since))).Single();
    }

    /// <summary>Speichert einen vollständigen Abruf ganz oder gar nicht.</summary>
    /// <param name="from">
    /// Erster Tag, den die Bank sicher vollständig geliefert hat. Ohne Angabe gilt der Tag nach der ältesten gelieferten Buchung.
    /// </param>
    /// <returns>Anzahl der neuen gebuchten Umsätze.</returns>
    public int SaveFetch(
        long accountId, DateTimeOffset at, DateOnly? from,
        IReadOnlyList<Balance> balances, IReadOnlyList<Transaction> transactions)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        foreach (var balance in balances)
        {
            Execute(connection, """
                INSERT OR REPLACE INTO balances (account_id, type, currency, fetched_at, amount_minor, reference_date)
                VALUES ($account, $type, $currency, $at, $amount, $reference)
                """,
                ("$account", accountId), ("$type", balance.BalanceType), ("$currency", balance.BalanceAmount.Currency),
                ("$at", Text(at)), ("$amount", Money.ToMinorUnits(balance.BalanceAmount)), ("$reference", Text(balance.ReferenceDate)));
        }

        // Vorgemerkte Umsätze haben keine stabile Kennung, deshalb gilt immer nur der letzte Stand.
        Execute(connection, "DELETE FROM transactions WHERE account_id = $account AND status <> $booked",
            ("$account", accountId), ("$booked", Booked));

        var known = Query(connection, "SELECT dedupe_key FROM transactions WHERE account_id = $account",
            row => row.GetString(0), ("$account", accountId)).ToHashSet();
        var delivered = new HashSet<string>();
        var newBooked = 0;
        foreach (var (key, item) in WithKeys(transactions))
        {
            var isNewInFetch = delivered.Add(key);
            if (isNewInFetch && !known.Contains(key) && item.Status == Booked)
                newBooked++;

            Execute(connection, """
                INSERT INTO transactions
                    (account_id, dedupe_key, status, booking_date, value_date, amount_minor, currency, counterparty, description,
                     counterparty_account, bank_code, reference, merchant_category)
                VALUES ($account, $key, $status, $booking, $value, $amount, $currency, $counterparty, $description,
                        $counterpartyAccount, $bankCode, $reference, $merchantCategory)
                ON CONFLICT (account_id, dedupe_key) DO UPDATE SET
                    status = excluded.status, booking_date = excluded.booking_date, value_date = excluded.value_date,
                    counterparty = excluded.counterparty, description = excluded.description,
                    counterparty_account = excluded.counterparty_account, bank_code = excluded.bank_code,
                    reference = excluded.reference, merchant_category = excluded.merchant_category, removed_at = NULL
                """,
                ("$account", accountId), ("$key", key), ("$status", item.Status ?? "OTHR"),
                ("$booking", Text(item.BookingDate)), ("$value", Text(item.ValueDate)),
                ("$amount", Money.ToSignedMinorUnits(item)), ("$currency", item.TransactionAmount.Currency),
                ("$counterparty", CounterpartyOf(item)), ("$description", DescriptionOf(item)),
                ("$counterpartyAccount", CounterpartyAccountOf(item)), ("$bankCode", BankCodeOf(item.BankTransactionCode)),
                ("$reference", item.ReferenceNumber), ("$merchantCategory", item.MerchantCategoryCode));
        }

        MarkRemoved(connection, accountId, at, from, transactions, delivered);

        Execute(connection, "UPDATE accounts SET last_synced_at = $at WHERE id = $account",
            ("$at", Text(at)), ("$account", accountId));
        transaction.Commit();
        return newBooked;
    }

    public IReadOnlyList<StoredBalance> GetLatestBalances(long accountId)
    {
        using var connection = Open();
        return Query(connection, """
            SELECT type, amount_minor, currency, fetched_at FROM balances
            WHERE account_id = $account AND fetched_at = (SELECT max(fetched_at) FROM balances WHERE account_id = $account)
            ORDER BY type, currency
            """,
            row => new StoredBalance(row.GetString(0), row.GetInt64(1), row.GetString(2), Time(row.GetString(3))),
            ("$account", accountId));
    }

    private const string TransactionColumns =
        "status, booking_date, amount_minor, currency, counterparty, description, value_date, counterparty_account, bank_code, reference, merchant_category";

    public IReadOnlyList<StoredTransaction> GetTransactions(long accountId, int limit = int.MaxValue)
    {
        using var connection = Open();
        return Query(connection, $"""
            SELECT {TransactionColumns}
            FROM transactions
            WHERE account_id = $account AND removed_at IS NULL
            ORDER BY booking_date IS NOT NULL, booking_date DESC, id
            LIMIT $limit
            """,
            ReadTransaction,
            ("$account", accountId), ("$limit", limit));
    }

    /// <summary>Alle gültigen Umsätze aller Konten, für Auswertungen über den ganzen Haushalt.</summary>
    public IReadOnlyList<(long Id, long AccountId, StoredTransaction Transaction)> GetAllTransactions()
    {
        using var connection = Open();
        return Query(connection, $"SELECT {TransactionColumns}, id, account_id FROM transactions WHERE removed_at IS NULL",
            row => (row.GetInt64(11), row.GetInt64(12), ReadTransaction(row)));
    }

    private static StoredTransaction ReadTransaction(SqliteDataReader row) => new(
        row.GetString(0), DateOrNull(row, 1), row.GetInt64(2), row.GetString(3), TextOrNull(row, 4), TextOrNull(row, 5),
        DateOrNull(row, 6), TextOrNull(row, 7), TextOrNull(row, 8), TextOrNull(row, 9), TextOrNull(row, 10));

    public void Dispose()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    /// <summary>
    /// Manche Banken ersetzen eine Buchung nachträglich, N26 etwa die Autorisierung einer Kartenzahlung durch die endgültige
    /// Buchung. Fehlt eine bekannte Buchung im abgerufenen Zeitraum, wird sie ausgeblendet, aber nicht gelöscht.
    /// </summary>
    private static void MarkRemoved(
        SqliteConnection connection, long accountId, DateTimeOffset at, DateOnly? from,
        IReadOnlyList<Transaction> transactions, HashSet<string> delivered)
    {
        var oldest = transactions.Where(t => t.Status == Booked).Min(t => t.BookingDate);
        if (oldest is null)
            return; // Eine leere Antwort ist eher eine Störung als ein leeres Konto.

        var completeFrom = from ?? oldest.Value.AddDays(1);
        var missing = Query(connection, """
            SELECT id, dedupe_key FROM transactions
            WHERE account_id = $account AND status = $booked AND removed_at IS NULL AND booking_date >= $from
            """,
            row => (Id: row.GetInt64(0), Key: row.GetString(1)),
            ("$account", accountId), ("$booked", Booked), ("$from", Text(completeFrom)))
            .Where(row => !delivered.Contains(row.Key));

        foreach (var (id, _) in missing)
            Execute(connection, "UPDATE transactions SET removed_at = $at WHERE id = $id", ("$at", Text(at)), ("$id", id));
    }

    /// <summary>
    /// entry_reference ist nur innerhalb eines Kontos stabil und fehlt bei manchen Banken. Dann dient der Inhalt als Schlüssel,
    /// und gleiche Umsätze innerhalb eines Abrufs werden durchgezählt.
    /// </summary>
    private static IEnumerable<(string Key, Transaction Item)> WithKeys(IReadOnlyList<Transaction> transactions)
    {
        var occurrences = new Dictionary<string, int>();
        foreach (var item in transactions)
        {
            var amount = $"{Money.ToSignedMinorUnits(item)}{item.TransactionAmount.Currency}";
            if (item.Status == Booked && !string.IsNullOrEmpty(item.EntryReference))
            {
                yield return ($"ref:{item.EntryReference}|{amount}", item);
                continue;
            }

            var content = string.Join('\u001f',
                item.Status, Text(item.BookingDate), Text(item.ValueDate), Text(item.TransactionDate),
                amount, CounterpartyOf(item), DescriptionOf(item));
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            var number = occurrences[hash] = occurrences.GetValueOrDefault(hash) + 1;
            yield return ($"content:{hash}|{number}", item);
        }
    }

    private static string? CounterpartyOf(Transaction item) =>
        item.CreditDebitIndicator == "DBIT" ? item.Creditor?.Name : item.Debtor?.Name;

    private static string? CounterpartyAccountOf(Transaction item)
    {
        var account = item.CreditDebitIndicator == "DBIT" ? item.CreditorAccount : item.DebtorAccount;
        return account?.Iban ?? account?.Other?.Identification;
    }

    private static string? BankCodeOf(BankTransactionCode? code)
    {
        if (!string.IsNullOrEmpty(code?.Description))
            return code.Description;
        var parts = new[] { code?.Code, code?.SubCode }.Where(part => !string.IsNullOrEmpty(part));
        return string.Join('-', parts) is { Length: > 0 } text ? text : null;
    }

    private static string? DescriptionOf(Transaction item) =>
        item.RemittanceInformation is { Count: > 0 } lines ? string.Join('\n', lines) : null;

    /// <summary>Bringt die Datenbank auf den aktuellen Stand. Vorher entsteht eine Sicherung neben der Datei.</summary>
    private static void Migrate(SqliteConnection connection, string path)
    {
        if (Query(connection, "PRAGMA user_version", row => row.GetInt32(0)).Single() >= SchemaVersion)
            return;

        if (Query(connection, "SELECT count(*) FROM sqlite_master", row => row.GetInt32(0)).Single() > 0)
            BackUp(connection, Path.ChangeExtension(path, $".vor-version-{SchemaVersion}{Path.GetExtension(path)}"));

        using var transaction = connection.BeginTransaction();
        using var schema = new StreamReader(typeof(BankingStore).Assembly.GetManifestResourceStream("Schema.sql")!);
        Execute(connection, schema.ReadToEnd());
        AddMissingColumns(connection, "connections", "INTEGER REFERENCES people (id)", "person_id");
        AddMissingColumns(connection, "transactions", "TEXT", "counterparty_account", "bank_code", "reference", "merchant_category");
        Execute(connection, $"PRAGMA user_version = {SchemaVersion}");
        transaction.Commit();
    }

    private static void BackUp(SqliteConnection connection, string path)
    {
        CreatePrivateFile(path);
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        target.Open();
        connection.BackupDatabase(target);
    }

    private static void AddMissingColumns(SqliteConnection connection, string table, string type, params string[] columns)
    {
        var existing = Query(connection, $"SELECT name FROM pragma_table_info('{table}')", row => row.GetString(0));
        foreach (var column in columns.Except(existing))
            Execute(connection, $"ALTER TABLE {table} ADD COLUMN {column} {type}");
    }

    private static void CreatePrivateFile(string path)
    {
        if (File.Exists(path))
            return;

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(path, options);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        // CreateCommand übernimmt die laufende Transaktion der Verbindung.
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    private static List<T> Query<T>(
        SqliteConnection connection, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(map(reader));
        return rows;
    }

    private static string? TextOrNull(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    private static DateOnly? DateOrNull(SqliteDataReader row, int column) =>
        TextOrNull(row, column) is { } date ? DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

    private static string Text(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string? Text(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset Time(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
