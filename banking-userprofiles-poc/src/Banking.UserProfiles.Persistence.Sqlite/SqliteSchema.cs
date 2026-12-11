namespace Banking.UserProfiles.Persistence.Sqlite;

public static class SqliteSchema
{
    public const string Ddl = """
        CREATE TABLE IF NOT EXISTS users(
          id INTEGER PRIMARY KEY,
          username TEXT NOT NULL UNIQUE,
          email TEXT NOT NULL,
          full_name TEXT NOT NULL,
          status TEXT NOT NULL,
          version INTEGER NOT NULL DEFAULT 1,
          updated_utc TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS roles(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE);
        CREATE TABLE IF NOT EXISTS permissions(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE);
        CREATE TABLE IF NOT EXISTS role_permissions(
          role_id INTEGER NOT NULL REFERENCES roles(id),
          permission_id INTEGER NOT NULL REFERENCES permissions(id),
          PRIMARY KEY(role_id, permission_id)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS user_roles(
          user_id INTEGER NOT NULL REFERENCES users(id),
          role_id INTEGER NOT NULL REFERENCES roles(id),
          PRIMARY KEY(user_id, role_id)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS ix_user_roles_role ON user_roles(role_id);
        CREATE TABLE IF NOT EXISTS user_permissions(
          user_id INTEGER NOT NULL REFERENCES users(id),
          permission_id INTEGER NOT NULL REFERENCES permissions(id),
          PRIMARY KEY(user_id, permission_id)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS audit_log(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          occurred_utc TEXT NOT NULL,
          actor TEXT NOT NULL,
          action TEXT NOT NULL,
          target TEXT NOT NULL,
          detail TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS outbox(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          payload TEXT NOT NULL,
          created_utc TEXT NOT NULL,
          claimed_by TEXT NULL,
          claimed_utc TEXT NULL,
          dispatched_utc TEXT NULL);
        CREATE INDEX IF NOT EXISTS ix_outbox_pending ON outbox(id) WHERE dispatched_utc IS NULL;
        """;

    public static async Task EnsureCreatedAsync(SqliteDb db, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await SqliteDb.ExecAsync(c, "PRAGMA journal_mode=WAL;", ct); // persistent; lets readers run beside the writer
        await SqliteDb.ExecAsync(c, Ddl, ct);
    }
}
