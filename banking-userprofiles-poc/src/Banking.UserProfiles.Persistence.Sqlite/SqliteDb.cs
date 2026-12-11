using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Banking.UserProfiles.Persistence.Sqlite;

/// <summary>Connection + tiny ADO helpers. Transactions are explicit BEGIN/COMMIT so BEGIN IMMEDIATE (single-writer) is possible.</summary>
public sealed class SqliteDb(string connectionString)
{
    public string ConnectionString { get; } = connectionString;

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var c = new SqliteConnection(ConnectionString);
        await c.OpenAsync(ct);
        await ExecAsync(c, "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=15000;", ct);
        return c;
    }

    public static string Now() => DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture);
    public static DateTimeOffset ParseTime(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture);

    public static SqliteCommand Cmd(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static async Task<int> ExecAsync(SqliteConnection c, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Cmd(c, sql, args);
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<object?> ScalarAsync(SqliteConnection c, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        await using var cmd = Cmd(c, sql, args);
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is DBNull ? null : v;
    }

    public static async Task<string[]> StringsAsync(SqliteConnection c, string sql, CancellationToken ct, params (string, object?)[] args)
    {
        var list = new List<string>();
        await using var cmd = Cmd(c, sql, args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list.ToArray();
    }
}
