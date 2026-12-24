using Npgsql;
using Testcontainers.PostgreSql;

namespace FinanceBuddy.Banking.Tests;

/// <summary>
/// Eigene, leere Postgres-Datenbank je Test. Der Server ist ein Container, der einmal je Testlauf startet.
/// Ohne Docker nennt FINANCE_BUDDY_TEST_POSTGRES die Verbindung zu einem vorhandenen Server.
/// </summary>
public sealed class TestDatabase : IDisposable
{
    private static readonly Lazy<string> Server = new(() =>
        Environment.GetEnvironmentVariable("FINANCE_BUDDY_TEST_POSTGRES") is { Length: > 0 } existing
            ? existing
            : Task.Run(StartServerAsync).GetAwaiter().GetResult());

    private readonly string _name = $"test_{Guid.NewGuid():N}";

    public TestDatabase()
    {
        Run($"CREATE DATABASE {_name}");
        ConnectionString = new NpgsqlConnectionStringBuilder(Server.Value) { Database = _name }.ConnectionString;
    }

    public string ConnectionString { get; }

    public BankingStore OpenStore(string schema = "test") => new(ConnectionString, schema);

    public void Dispose() => Run($"DROP DATABASE {_name} WITH (FORCE)");

    private static void Run(string sql)
    {
        using var connection = new NpgsqlConnection(Server.Value);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    private static async Task<string> StartServerAsync()
    {
        // Dieselbe Hauptversion wie im Betrieb. Die Daten sind nach dem Testlauf wertlos, daher ohne fsync.
        var container = new PostgreSqlBuilder("postgres:18.3").WithCommand("-c", "fsync=off", "-c", "max_connections=300").Build();
        await container.StartAsync();
        return container.GetConnectionString();
    }
}
