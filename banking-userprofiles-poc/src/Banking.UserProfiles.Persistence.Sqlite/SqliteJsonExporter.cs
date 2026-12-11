using System.Text.Json;

namespace Banking.UserProfiles.Persistence.Sqlite;

/// <summary>Streams all users (with roles + direct permissions) to a JSON file: the "JSON sample" option.</summary>
public static class SqliteJsonExporter
{
    public static async Task<int> ExportAsync(string connectionString, string path, CancellationToken ct = default)
    {
        var db = new SqliteDb(connectionString);
        await using var c = await db.OpenAsync(ct);
        await using var cmd = SqliteDb.Cmd(c, """
            SELECT u.id,u.username,u.email,u.full_name,u.status,u.version,
              (SELECT group_concat(r.name) FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=u.id),
              (SELECT group_concat(p.name) FROM user_permissions up JOIN permissions p ON p.id=up.permission_id WHERE up.user_id=u.id)
            FROM users u ORDER BY u.id
            """);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await using var fs = File.Create(path);
        await using var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = false });
        w.WriteStartArray();
        var n = 0;
        while (await r.ReadAsync(ct))
        {
            w.WriteStartObject();
            w.WriteNumber("id", r.GetInt64(0));
            w.WriteString("username", r.GetString(1));
            w.WriteString("email", r.GetString(2));
            w.WriteString("fullName", r.GetString(3));
            w.WriteString("status", r.GetString(4));
            w.WriteNumber("version", r.GetInt64(5));
            WriteList(w, "roles", r.IsDBNull(6) ? null : r.GetString(6));
            WriteList(w, "directPermissions", r.IsDBNull(7) ? null : r.GetString(7));
            w.WriteEndObject();
            n++;
        }
        w.WriteEndArray();
        return n;
    }

    private static void WriteList(Utf8JsonWriter w, string name, string? csv)
    {
        w.WriteStartArray(name);
        if (csv is not null) foreach (var s in csv.Split(',')) w.WriteStringValue(s);
        w.WriteEndArray();
    }
}
