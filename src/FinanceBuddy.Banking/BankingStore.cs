using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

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

/// <summary>Speichert Freigaben, Konten, Salden und Umsätze in einem Schema einer Postgres-Datenbank.</summary>
public sealed partial class BankingStore : IDisposable
{
    /// <summary>Status einer gebuchten, also endgültigen Buchung.</summary>
    public const string Booked = "BOOK";

    // Beliebige feste Zahl. Mit dieser Sperre richtet immer nur ein Prozess die Datenbank ein.
    private const long SetupLock = 4_612_026;
    private readonly NpgsqlDataSource _database;

    /// <param name="schema">Trennt Datenbestände in derselben Datenbank und wird bei Bedarf angelegt.</param>
    public BankingStore(string connectionString, string schema)
    {
        _database = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = schema });
        try
        {
            Migrate(schema);
        }
        catch
        {
            _database.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Übernimmt einmalig die Daten einer SQLite-Datei, solange es hier noch kein Konto gibt. Die Datei bleibt unverändert.
    /// </summary>
    /// <returns>Anzahl der übernommenen Umsätze, auch der ausgeblendeten, oder null, wenn es nichts zu übernehmen gab.</returns>
    public int? ImportSqlite(string path)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "SELECT pg_advisory_xact_lock(@lock)", ("@lock", SetupLock));
        if (Query(connection, "SELECT EXISTS (SELECT FROM accounts)", row => row.GetBoolean(0)).Single())
            return null;

        var imported = SqliteImport.Run(connection, transaction, path);
        transaction.Commit();
        return imported;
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
            var known = Query(connection, "SELECT id, name, application_id FROM people ORDER BY id",
                row => (Id: row.GetInt64(0), Name: row.GetString(1), ApplicationId: row.GetString(2)));
            var match = known.Where(p => p.ApplicationId == person.ApplicationId)
                .Concat(known.Where(p => SameName(p.Name, person.Name) && people.All(other => other.ApplicationId != p.ApplicationId)))
                .Select(p => (long?)p.Id).FirstOrDefault();

            var values = new (string, object?)[] { ("@name", person.Name), ("@application", person.ApplicationId), ("@id", match) };
            ids.Add(Query(connection, match is null
                ? "INSERT INTO people (name, application_id) VALUES (@name, @application) RETURNING id"
                : "UPDATE people SET name = @name, application_id = @application WHERE id = @id RETURNING id",
                row => row.GetInt64(0), values).Single());
        }

        // Freigaben aus der Zeit vor den Personen gehören der zuerst eingerichteten Person.
        if (ids.Count > 0)
        {
            Execute(connection, """
                INSERT INTO account_owners (account_id, person_id)
                SELECT a.id, @person FROM accounts a JOIN connections c ON c.id = a.connection_id WHERE c.person_id IS NULL
                ON CONFLICT DO NOTHING
                """, ("@person", ids[0]));
            Execute(connection, "UPDATE connections SET person_id = @person WHERE person_id IS NULL", ("@person", ids[0]));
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
            VALUES (@state, @bank, @country, (SELECT id FROM people WHERE application_id = @application))
            """,
            ("@application", pending.ApplicationId), ("@state", pending.State), ("@bank", pending.Bank.Name), ("@country", pending.Bank.Country));
    }

    public PendingAuthorization? FindPendingAuthorization(string state)
    {
        using var connection = Open();
        return Query(connection,
            """
            SELECT c.state, c.bank_name, c.country, p.application_id
            FROM connections c JOIN people p ON p.id = c.person_id
            WHERE c.state = @state AND c.session_id IS NULL
            """,
            row => new PendingAuthorization(row.GetString(0), new Aspsp(row.GetString(1), row.GetString(2)), row.GetString(3)),
            ("@state", state)).SingleOrDefault();
    }

    public void SaveSession(BankSession session, string state)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();

        Execute(connection, "UPDATE connections SET session_id = @session, valid_until = @until WHERE state = @state",
            ("@session", session.SessionId), ("@until", session.Access.ValidUntil), ("@state", state));

        foreach (var account in session.Accounts.Where(a => a.Uid is not null))
        {
            Execute(connection, """
                INSERT INTO accounts (identification_hash, uid, connection_id, name, iban, currency)
                VALUES (@hash, @uid, (SELECT id FROM connections WHERE state = @state), @name, @iban, @currency)
                ON CONFLICT (identification_hash) DO UPDATE SET
                    uid = excluded.uid, connection_id = excluded.connection_id, name = excluded.name,
                    iban = excluded.iban, currency = excluded.currency
                """,
                ("@hash", account.IdentificationHash), ("@uid", account.Uid), ("@state", state),
                ("@name", account.Name), ("@iban", account.AccountId?.Iban), ("@currency", account.Currency));
            Execute(connection, """
                INSERT INTO account_owners (account_id, person_id)
                SELECT a.id, c.person_id FROM accounts a JOIN connections c ON c.id = a.connection_id
                WHERE a.identification_hash = @hash AND c.person_id IS NOT NULL
                ON CONFLICT DO NOTHING
                """, ("@hash", account.IdentificationHash));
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
                Time(row, 6), row.IsDBNull(7) ? null : Time(row, 7),
                TextOrNull(row, 8), [.. owners[row.GetInt64(0)]]));
    }

    public void RecordFetchAttempt(long accountId, DateTimeOffset at)
    {
        using var connection = Open();
        Execute(connection, "INSERT INTO fetch_attempts (account_id, attempted_at) VALUES (@account, @at)",
            ("@account", accountId), ("@at", at));
    }

    public int CountFetchAttemptsSince(long accountId, DateTimeOffset since)
    {
        using var connection = Open();
        return Query(connection,
            "SELECT count(*) FROM fetch_attempts WHERE account_id = @account AND attempted_at >= @since",
            row => row.GetInt32(0), ("@account", accountId), ("@since", since)).Single();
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
                INSERT INTO balances (account_id, type, currency, fetched_at, amount_minor, reference_date)
                VALUES (@account, @type, @currency, @at, @amount, @reference)
                ON CONFLICT (account_id, type, currency, fetched_at) DO UPDATE SET
                    amount_minor = excluded.amount_minor, reference_date = excluded.reference_date
                """,
                ("@account", accountId), ("@type", balance.BalanceType), ("@currency", balance.BalanceAmount.Currency),
                ("@at", at), ("@amount", Money.ToMinorUnits(balance.BalanceAmount)), ("@reference", balance.ReferenceDate));
        }

        // Vorgemerkte Umsätze haben keine stabile Kennung, deshalb gilt immer nur der letzte Stand.
        Execute(connection, "DELETE FROM transactions WHERE account_id = @account AND status <> @booked",
            ("@account", accountId), ("@booked", Booked));

        var known = Query(connection, "SELECT dedupe_key FROM transactions WHERE account_id = @account",
            row => row.GetString(0), ("@account", accountId)).ToHashSet();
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
                VALUES (@account, @key, @status, @booking, @value, @amount, @currency, @counterparty, @description,
                        @counterpartyAccount, @bankCode, @reference, @merchantCategory)
                ON CONFLICT (account_id, dedupe_key) DO UPDATE SET
                    status = excluded.status, booking_date = excluded.booking_date, value_date = excluded.value_date,
                    counterparty = excluded.counterparty, description = excluded.description,
                    counterparty_account = excluded.counterparty_account, bank_code = excluded.bank_code,
                    reference = excluded.reference, merchant_category = excluded.merchant_category, removed_at = NULL
                """,
                ("@account", accountId), ("@key", key), ("@status", item.Status ?? "OTHR"),
                ("@booking", item.BookingDate), ("@value", item.ValueDate),
                ("@amount", Money.ToSignedMinorUnits(item)), ("@currency", item.TransactionAmount.Currency),
                ("@counterparty", CounterpartyOf(item)), ("@description", DescriptionOf(item)),
                ("@counterpartyAccount", CounterpartyAccountOf(item)), ("@bankCode", BankCodeOf(item.BankTransactionCode)),
                ("@reference", item.ReferenceNumber), ("@merchantCategory", item.MerchantCategoryCode));
        }

        MarkRemoved(connection, accountId, at, from, transactions, delivered);

        Execute(connection, "UPDATE accounts SET last_synced_at = @at WHERE id = @account",
            ("@at", at), ("@account", accountId));
        transaction.Commit();
        return newBooked;
    }

    public IReadOnlyList<StoredBalance> GetLatestBalances(long accountId)
    {
        using var connection = Open();
        return Query(connection, """
            SELECT type, amount_minor, currency, fetched_at FROM balances
            WHERE account_id = @account AND fetched_at = (SELECT max(fetched_at) FROM balances WHERE account_id = @account)
            ORDER BY type, currency
            """,
            row => new StoredBalance(row.GetString(0), row.GetInt64(1), row.GetString(2), Time(row, 3)),
            ("@account", accountId));
    }

    private const string TransactionColumns =
        "status, booking_date, amount_minor, currency, counterparty, description, value_date, counterparty_account, bank_code, reference, merchant_category";

    public IReadOnlyList<StoredTransaction> GetTransactions(long accountId, int limit = int.MaxValue)
    {
        using var connection = Open();
        return Query(connection, $"""
            SELECT {TransactionColumns}
            FROM transactions
            WHERE account_id = @account AND removed_at IS NULL
            ORDER BY booking_date IS NOT NULL, booking_date DESC, id
            LIMIT @limit
            """,
            ReadTransaction,
            ("@account", accountId), ("@limit", limit));
    }

    /// <summary>Alle gültigen Umsätze aller Konten, für Auswertungen über den ganzen Haushalt.</summary>
    public IReadOnlyList<(long Id, long AccountId, StoredTransaction Transaction)> GetAllTransactions()
    {
        using var connection = Open();
        return Query(connection, $"SELECT {TransactionColumns}, id, account_id FROM transactions WHERE removed_at IS NULL",
            row => (row.GetInt64(11), row.GetInt64(12), ReadTransaction(row)));
    }

    private static StoredTransaction ReadTransaction(NpgsqlDataReader row) => new(
        row.GetString(0), DateOrNull(row, 1), row.GetInt64(2), row.GetString(3), TextOrNull(row, 4), TextOrNull(row, 5),
        DateOrNull(row, 6), TextOrNull(row, 7), TextOrNull(row, 8), TextOrNull(row, 9), TextOrNull(row, 10));

    public void Dispose() => _database.Dispose();

    /// <summary>
    /// Manche Banken ersetzen eine Buchung nachträglich, N26 etwa die Autorisierung einer Kartenzahlung durch die endgültige
    /// Buchung. Fehlt eine bekannte Buchung im abgerufenen Zeitraum, wird sie ausgeblendet, aber nicht gelöscht.
    /// </summary>
    private static void MarkRemoved(
        NpgsqlConnection connection, long accountId, DateTimeOffset at, DateOnly? from,
        IReadOnlyList<Transaction> transactions, HashSet<string> delivered)
    {
        var oldest = transactions.Where(t => t.Status == Booked).Min(t => t.BookingDate);
        if (oldest is null)
            return; // Eine leere Antwort ist eher eine Störung als ein leeres Konto.

        var completeFrom = from ?? oldest.Value.AddDays(1);
        var missing = Query(connection, """
            SELECT id, dedupe_key FROM transactions
            WHERE account_id = @account AND status = @booked AND removed_at IS NULL AND booking_date >= @from
            """,
            row => (Id: row.GetInt64(0), Key: row.GetString(1)),
            ("@account", accountId), ("@booked", Booked), ("@from", completeFrom))
            .Where(row => !delivered.Contains(row.Key));

        foreach (var (id, _) in missing)
            Execute(connection, "UPDATE transactions SET removed_at = @at WHERE id = @id", ("@at", at), ("@id", id));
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

    /// <summary>
    /// Führt alle noch fehlenden Skripte aus dem Ordner Schema in der Reihenfolge ihrer Namen aus, ganz oder gar nicht.
    /// Für eine Änderung kommt ein neues Skript dazu, ausgelieferte Skripte bleiben unverändert.
    /// </summary>
    private void Migrate(string schema)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        Execute(connection, "SELECT pg_advisory_xact_lock(@lock)", ("@lock", SetupLock));
        Execute(connection, $"""
            CREATE SCHEMA IF NOT EXISTS "{schema}";
            CREATE TABLE IF NOT EXISTS schema_scripts (name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now());
            """);

        var applied = Query(connection, "SELECT name FROM schema_scripts", row => row.GetString(0));
        var assembly = typeof(BankingStore).Assembly;
        foreach (var name in assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("Schema/", StringComparison.Ordinal)).Except(applied).Order(StringComparer.Ordinal))
        {
            using var script = new StreamReader(assembly.GetManifestResourceStream(name)!);
            Execute(connection, script.ReadToEnd());
            Execute(connection, "INSERT INTO schema_scripts (name) VALUES (@name)", ("@name", name));
        }

        transaction.Commit();
    }

    private NpgsqlConnection Open() => _database.OpenConnection();

    private static NpgsqlCommand Command(NpgsqlConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value switch
            {
                null => DBNull.Value,
                DateTimeOffset time => time.ToUniversalTime(), // Npgsql nimmt für timestamptz nur UTC an.
                _ => value,
            });
        return command;
    }

    private static void Execute(NpgsqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        command.ExecuteNonQuery();
    }

    private static List<T> Query<T>(
        NpgsqlConnection connection, string sql, Func<NpgsqlDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(map(reader));
        return rows;
    }

    private static string? TextOrNull(NpgsqlDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    private static DateOnly? DateOrNull(NpgsqlDataReader row, int column) =>
        row.IsDBNull(column) ? null : row.GetFieldValue<DateOnly>(column);

    private static DateTimeOffset Time(NpgsqlDataReader row, int column) => row.GetFieldValue<DateTimeOffset>(column);

    // Fließt in dedupe_key ein. Eine andere Schreibweise würde gespeicherte Umsätze verdoppeln.
    private static string? Text(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
