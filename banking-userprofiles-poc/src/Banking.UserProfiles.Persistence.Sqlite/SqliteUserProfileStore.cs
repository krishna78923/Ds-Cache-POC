using System.Text.Json;
using Banking.UserProfiles.Contracts;
using Microsoft.Data.Sqlite;

namespace Banking.UserProfiles.Persistence.Sqlite;

/// <summary>
/// Source of truth. Every mutation is ONE transaction containing: data change + version bump + audit row + outbox row.
/// BEGIN IMMEDIATE serialises writers, and the version check gives optimistic concurrency to callers.
/// </summary>
public sealed class SqliteUserProfileStore(SqliteDb db) : IUserProfileStore
{
    public async Task PingAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await SqliteDb.ScalarAsync(c, "SELECT 1 FROM users LIMIT 1", ct); // also fails fast if schema is missing
    }

    public async Task<UserProfileDto?> GetAsync(long id, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await SqliteDb.ExecAsync(c, "BEGIN", ct); // one snapshot for all the reads below
        try { return await LoadCoreAsync(c, id, ct); }
        finally { await SafeEndAsync(c, "COMMIT"); }
    }

    public async Task<long?> GetVersionAsync(long id, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var v = await SqliteDb.ScalarAsync(c, "SELECT version FROM users WHERE id=@id", ct, ("@id", id));
        return v is null ? null : Convert.ToInt64(v);
    }

    public async Task<UserPage> GetPageAsync(int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        await using var c = await db.OpenAsync(ct);
        var total = Convert.ToInt32(await SqliteDb.ScalarAsync(c, "SELECT COUNT(*) FROM users", ct));
        var items = new List<UserSummary>(pageSize);
        await using var cmd = SqliteDb.Cmd(c,
            "SELECT id,username,email,status FROM users ORDER BY id LIMIT @take OFFSET @skip",
            ("@take", pageSize), ("@skip", (page - 1) * pageSize));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            items.Add(new UserSummary(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        return new UserPage(page, pageSize, total, items.ToArray());
    }

    public async Task<AccessCatalog> GetCatalogAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await SqliteDb.ExecAsync(c, "BEGIN", ct);
        try { return await LoadCatalogCoreAsync(c, ct); }
        finally { await SafeEndAsync(c, "COMMIT"); }
    }

    public async Task<UpdateOutcome> UpdateAccessAsync(long id, UpdateAccessCommand command, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await SqliteDb.ExecAsync(c, "BEGIN IMMEDIATE", ct);
        var committed = false;
        try
        {
            var current = await LoadCoreAsync(c, id, ct);
            if (current is null) return new(OutcomeStatus.NotFound, null, $"User {id} not found");
            if (command.ExpectedVersion is long expected && expected != current.Version)
                return new(OutcomeStatus.VersionConflict, current, $"Expected version {expected}, current is {current.Version}");

            var catalog = await LoadMapsAsync(c, ct);
            var (roles, rolesError) = Canonicalise(command.Roles, catalog.Roles, "role");
            var (perms, permsError) = Canonicalise(command.DirectPermissions, catalog.Permissions, "permission");
            if (rolesError is not null || permsError is not null)
                return new(OutcomeStatus.Invalid, current, rolesError ?? permsError);

            var rolesChanged = roles is not null && !roles.SequenceEqual(current.Roles, StringComparer.Ordinal);
            var permsChanged = perms is not null && !perms.SequenceEqual(current.DirectPermissions, StringComparer.Ordinal);
            if (!rolesChanged && !permsChanged) return new(OutcomeStatus.Ok, current, "No change");

            if (rolesChanged)
            {
                await SqliteDb.ExecAsync(c, "DELETE FROM user_roles WHERE user_id=@u", ct, ("@u", id));
                foreach (var r in roles!)
                    await SqliteDb.ExecAsync(c, "INSERT INTO user_roles(user_id,role_id) VALUES(@u,@r)", ct, ("@u", id), ("@r", catalog.Roles[r]));
            }
            if (permsChanged)
            {
                await SqliteDb.ExecAsync(c, "DELETE FROM user_permissions WHERE user_id=@u", ct, ("@u", id));
                foreach (var p in perms!)
                    await SqliteDb.ExecAsync(c, "INSERT INTO user_permissions(user_id,permission_id) VALUES(@u,@p)", ct, ("@u", id), ("@p", catalog.Permissions[p]));
            }

            var now = SqliteDb.Now();
            var newVersion = current.Version + 1;
            var rows = await SqliteDb.ExecAsync(c,
                "UPDATE users SET version=@nv, updated_utc=@now WHERE id=@id AND version=@v", ct,
                ("@nv", newVersion), ("@now", now), ("@id", id), ("@v", current.Version));
            if (rows != 1) throw new InvalidOperationException("Version guard failed inside a write transaction");

            var after = await LoadCoreAsync(c, id, ct);
            await AuditAsync(c, command.ChangedBy, "USER_ACCESS_UPDATED", $"user:{id}", new
            {
                version = new { from = current.Version, to = newVersion },
                roles = new { before = current.Roles, after = after!.Roles },
                directPermissions = new { before = current.DirectPermissions, after = after.DirectPermissions },
                reason = command.Reason
            }, ct);
            await EnqueueAsync(c, new ProfileEvent(0, ProfileEventKind.UserChanged, id, newVersion, null, DateTimeOffset.UtcNow, command.ChangedBy), now, ct);

            await SqliteDb.ExecAsync(c, "COMMIT", ct);
            committed = true;
            return new(OutcomeStatus.Ok, after, null);
        }
        finally { if (!committed) await SafeEndAsync(c, "ROLLBACK"); }
    }

    public async Task<RoleUpdateOutcome> UpdateRolePermissionsAsync(string role, string[] permissions, string changedBy, string? reason, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        await SqliteDb.ExecAsync(c, "BEGIN IMMEDIATE", ct);
        var committed = false;
        try
        {
            var maps = await LoadMapsAsync(c, ct);
            if (!maps.Roles.TryGetValue(role, out var roleId))
                return new(OutcomeStatus.NotFound, 0, $"Role '{role}' not found");
            var canonicalRole = maps.Roles.Keys.First(k => string.Equals(k, role, StringComparison.OrdinalIgnoreCase));
            var (wanted, error) = Canonicalise(permissions, maps.Permissions, "permission");
            if (error is not null) return new(OutcomeStatus.Invalid, 0, error);

            var before = await SqliteDb.StringsAsync(c,
                "SELECT p.name FROM role_permissions rp JOIN permissions p ON p.id=rp.permission_id WHERE rp.role_id=@r ORDER BY p.name", ct, ("@r", roleId));
            if (wanted!.SequenceEqual(before, StringComparer.Ordinal)) return new(OutcomeStatus.Ok, 0, "No change");

            await SqliteDb.ExecAsync(c, "DELETE FROM role_permissions WHERE role_id=@r", ct, ("@r", roleId));
            foreach (var p in wanted!)
                await SqliteDb.ExecAsync(c, "INSERT INTO role_permissions(role_id,permission_id) VALUES(@r,@p)", ct, ("@r", roleId), ("@p", maps.Permissions[p]));

            // Every holder's EFFECTIVE permissions changed, so every holder's profile version must move.
            var now = SqliteDb.Now();
            var affected = await SqliteDb.ExecAsync(c,
                "UPDATE users SET version=version+1, updated_utc=@now WHERE id IN (SELECT user_id FROM user_roles WHERE role_id=@r)", ct,
                ("@now", now), ("@r", roleId));

            await AuditAsync(c, changedBy, "ROLE_PERMISSIONS_UPDATED", $"role:{canonicalRole}",
                new { before, after = wanted, affectedUsers = affected, reason }, ct);
            await EnqueueAsync(c, new ProfileEvent(0, ProfileEventKind.RoleChanged, 0, 0, canonicalRole, DateTimeOffset.UtcNow, changedBy), now, ct);

            await SqliteDb.ExecAsync(c, "COMMIT", ct);
            committed = true;
            return new(OutcomeStatus.Ok, affected, null);
        }
        finally { if (!committed) await SafeEndAsync(c, "ROLLBACK"); }
    }

    // ---------------- helpers ----------------

    private static async Task<UserProfileDto?> LoadCoreAsync(SqliteConnection c, long id, CancellationToken ct)
    {
        string username, email, fullName, status, updated;
        long version;
        await using (var cmd = SqliteDb.Cmd(c,
            "SELECT username,email,full_name,status,version,updated_utc FROM users WHERE id=@id", ("@id", id)))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return null;
            username = r.GetString(0); email = r.GetString(1); fullName = r.GetString(2);
            status = r.GetString(3); version = r.GetInt64(4); updated = r.GetString(5);
        }
        var roles = await SqliteDb.StringsAsync(c,
            "SELECT r.name FROM user_roles ur JOIN roles r ON r.id=ur.role_id WHERE ur.user_id=@id ORDER BY r.name", ct, ("@id", id));
        var direct = await SqliteDb.StringsAsync(c,
            "SELECT p.name FROM user_permissions up JOIN permissions p ON p.id=up.permission_id WHERE up.user_id=@id ORDER BY p.name", ct, ("@id", id));
        var effective = await SqliteDb.StringsAsync(c, """
            SELECT p.name FROM permissions p WHERE p.id IN (
              SELECT permission_id FROM user_permissions WHERE user_id=@id
              UNION
              SELECT rp.permission_id FROM role_permissions rp JOIN user_roles ur ON ur.role_id=rp.role_id WHERE ur.user_id=@id)
            ORDER BY p.name
            """, ct, ("@id", id));
        return new UserProfileDto(id, username, email, fullName, status, version, roles, direct, effective, SqliteDb.ParseTime(updated));
    }

    private sealed record Maps(Dictionary<string, long> Roles, Dictionary<string, long> Permissions);

    private static async Task<Maps> LoadMapsAsync(SqliteConnection c, CancellationToken ct)
    {
        var roles = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var perms = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = SqliteDb.Cmd(c, "SELECT id,name FROM roles"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) roles[r.GetString(1)] = r.GetInt64(0);
        await using (var cmd = SqliteDb.Cmd(c, "SELECT id,name FROM permissions"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) perms[r.GetString(1)] = r.GetInt64(0);
        return new Maps(roles, perms);
    }

    private static async Task<AccessCatalog> LoadCatalogCoreAsync(SqliteConnection c, CancellationToken ct)
    {
        var permissions = await SqliteDb.StringsAsync(c, "SELECT name FROM permissions ORDER BY name", ct);
        var roleNames = await SqliteDb.StringsAsync(c, "SELECT name FROM roles ORDER BY name", ct);
        var roles = new List<RoleInfo>();
        foreach (var name in roleNames)
        {
            var perms = await SqliteDb.StringsAsync(c, """
                SELECT p.name FROM role_permissions rp
                JOIN roles r ON r.id=rp.role_id JOIN permissions p ON p.id=rp.permission_id
                WHERE r.name=@n ORDER BY p.name
                """, ct, ("@n", name));
            roles.Add(new RoleInfo(name, perms));
        }
        return new AccessCatalog(roles.ToArray(), permissions);
    }

    /// <summary>Distinct + canonical-cased + sorted (ordinal). Null input means "unchanged".</summary>
    private static (string[]? Names, string? Error) Canonicalise(string[]? input, Dictionary<string, long> known, string kind)
    {
        if (input is null) return (null, null);
        var canonical = new SortedSet<string>(StringComparer.Ordinal);
        var unknown = new List<string>();
        foreach (var raw in input)
        {
            var key = raw?.Trim() ?? "";
            var match = known.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
            if (match is null) unknown.Add(key); else canonical.Add(match);
        }
        return unknown.Count > 0
            ? (null, $"Unknown {kind}(s): {string.Join(", ", unknown)}")
            : (canonical.ToArray(), null);
    }

    private static Task AuditAsync(SqliteConnection c, string actor, string action, string target, object detail, CancellationToken ct) =>
        SqliteDb.ExecAsync(c,
            "INSERT INTO audit_log(occurred_utc,actor,action,target,detail) VALUES(@t,@a,@act,@tg,@d)", ct,
            ("@t", SqliteDb.Now()), ("@a", actor), ("@act", action), ("@tg", target), ("@d", JsonSerializer.Serialize(detail)));

    private static Task EnqueueAsync(SqliteConnection c, ProfileEvent e, string now, CancellationToken ct) =>
        SqliteDb.ExecAsync(c, "INSERT INTO outbox(payload,created_utc) VALUES(@p,@t)", ct,
            ("@p", ProfileEventJson.Serialize(e)), ("@t", now));

    private static async Task SafeEndAsync(SqliteConnection c, string verb)
    {
        try { await SqliteDb.ExecAsync(c, verb, CancellationToken.None); }
        catch (SqliteException) { /* transaction already finished */ }
    }
}
