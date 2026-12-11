using Banking.UserProfiles.Contracts;

namespace Banking.UserProfiles.Persistence.Sqlite;

public sealed class SqliteOutboxStore(SqliteDb db) : IOutboxStore
{
    public async Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(string owner, int max, TimeSpan claimTimeout, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var now = DateTimeOffset.UtcNow;
        // Single atomic statement: competing silos never receive the same row until the claim goes stale.
        await using var cmd = SqliteDb.Cmd(c, """
            UPDATE outbox SET claimed_by=@o, claimed_utc=@now
            WHERE id IN (
              SELECT id FROM outbox
              WHERE dispatched_utc IS NULL AND (claimed_utc IS NULL OR claimed_utc < @stale)
              ORDER BY id LIMIT @max)
            RETURNING id, payload
            """,
            ("@o", owner), ("@now", now.ToString("o")), ("@stale", (now - claimTimeout).ToString("o")), ("@max", max));
        var list = new List<OutboxMessage>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(new OutboxMessage(r.GetInt64(0), r.GetString(1)));
        return list.OrderBy(m => m.Id).ToList();
    }

    public async Task MarkDispatchedAsync(IReadOnlyCollection<long> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return;
        await using var c = await db.OpenAsync(ct);
        await SqliteDb.ExecAsync(c, "BEGIN", ct);
        try
        {
            var now = SqliteDb.Now();
            foreach (var id in ids)
                await SqliteDb.ExecAsync(c, "UPDATE outbox SET dispatched_utc=@now WHERE id=@id", ct, ("@now", now), ("@id", id));
            await SqliteDb.ExecAsync(c, "COMMIT", ct);
        }
        catch { await SqliteDb.ExecAsync(c, "ROLLBACK", CancellationToken.None); throw; }
    }

    public async Task<int> PurgeDispatchedAsync(TimeSpan olderThan, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await SqliteDb.ExecAsync(c,
            "DELETE FROM outbox WHERE dispatched_utc IS NOT NULL AND dispatched_utc < @cut", ct,
            ("@cut", (DateTimeOffset.UtcNow - olderThan).ToString("o")));
    }
}
