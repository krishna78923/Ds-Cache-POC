using Banking.UserProfiles.Contracts;
using Banking.UserProfiles.Grains;
using Banking.UserProfiles.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Banking.UserProfiles.Tests;

public sealed class LruTrackerTests
{
    [Fact]
    public void Evicts_least_recently_used_when_over_capacity()
    {
        var lru = new LruTracker<long>(3);
        lru.Touch(1); lru.Touch(2); lru.Touch(3);
        var victims = lru.Touch(4);
        Assert.Equal([1L], victims);
        Assert.Equal(3, lru.Count);
    }

    [Fact]
    public void Touch_refreshes_recency()
    {
        var lru = new LruTracker<long>(3);
        lru.Touch(1); lru.Touch(2); lru.Touch(3);
        lru.Touch(1); // 2 is now the oldest
        Assert.Equal([2L], lru.Touch(4));
        Assert.Equal([4L, 1L, 3L], lru.Snapshot(10));
    }

    [Fact]
    public void Remove_frees_a_slot()
    {
        var lru = new LruTracker<long>(2);
        lru.Touch(1); lru.Touch(2);
        Assert.True(lru.Remove(1));
        Assert.Empty(lru.Touch(3));
        Assert.False(lru.Remove(99));
    }
}

public sealed class DbFixture : IAsyncLifetime
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"userprofiles-{Guid.NewGuid():N}.db");
    public string ConnectionString => $"Data Source={_path};Pooling=False;Default Timeout=15";
    public SqliteUserProfileStore Store { get; private set; } = null!;
    public SqliteOutboxStore Outbox { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await SqliteSeeder.SeedAsync(ConnectionString, userCount: 300, randomSeed: 7);
        var db = new SqliteDb(ConnectionString);
        Store = new SqliteUserProfileStore(db);
        Outbox = new SqliteOutboxStore(db);
    }

    public async Task<long> CountAsync(string sql)
    {
        await using var c = new SqliteConnection(ConnectionString);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    public Task DisposeAsync()
    {
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm" })
            try { File.Delete(f); } catch { /* best effort */ }
        return Task.CompletedTask;
    }
}

public sealed class StoreTests(DbFixture f) : IClassFixture<DbFixture>
{
    [Fact]
    public async Task Get_returns_roles_and_effective_permissions()
    {
        var p = await f.Store.GetAsync(10, default);
        Assert.NotNull(p);
        Assert.NotEmpty(p!.Roles);
        Assert.NotEmpty(p.EffectivePermissions);
        Assert.All(p.DirectPermissions, d => Assert.Contains(d, p.EffectivePermissions));
    }

    [Fact]
    public async Task Update_bumps_version_and_writes_audit_and_outbox_atomically()
    {
        var before = (await f.Store.GetAsync(11, default))!;
        var target = before.Roles.SequenceEqual(["AUDITOR"]) ? new[] { "TELLER" } : new[] { "AUDITOR" };
        var audits = await f.CountAsync("SELECT COUNT(*) FROM audit_log");
        var outbox = await f.CountAsync("SELECT COUNT(*) FROM outbox");

        var o = await f.Store.UpdateAccessAsync(11, new UpdateAccessCommand(target, null, before.Version, "test", "unit test"), default);

        Assert.Equal(OutcomeStatus.Ok, o.Status);
        Assert.Equal(before.Version + 1, o.Profile!.Version);
        Assert.Equal(target, o.Profile.Roles);
        Assert.Equal(audits + 1, await f.CountAsync("SELECT COUNT(*) FROM audit_log"));
        Assert.Equal(outbox + 1, await f.CountAsync("SELECT COUNT(*) FROM outbox"));
    }

    [Fact]
    public async Task Stale_expected_version_is_rejected_and_nothing_is_written()
    {
        var before = (await f.Store.GetAsync(12, default))!;
        var o = await f.Store.UpdateAccessAsync(12, new UpdateAccessCommand(["AUDITOR"], null, before.Version + 5, "test", null), default);
        Assert.Equal(OutcomeStatus.VersionConflict, o.Status);
        Assert.Equal(before.Version, (await f.Store.GetAsync(12, default))!.Version);
    }

    [Fact]
    public async Task Identical_roles_do_not_bump_version_or_emit_events()
    {
        var before = (await f.Store.GetAsync(13, default))!;
        var outbox = await f.CountAsync("SELECT COUNT(*) FROM outbox");
        var o = await f.Store.UpdateAccessAsync(13, new UpdateAccessCommand(before.Roles, null, null, "test", null), default);
        Assert.Equal(OutcomeStatus.Ok, o.Status);
        Assert.Equal(before.Version, o.Profile!.Version);
        Assert.Equal(outbox, await f.CountAsync("SELECT COUNT(*) FROM outbox"));
    }

    [Fact]
    public async Task Unknown_role_is_invalid()
    {
        var o = await f.Store.UpdateAccessAsync(14, new UpdateAccessCommand(["NOT_A_ROLE"], null, null, "test", null), default);
        Assert.Equal(OutcomeStatus.Invalid, o.Status);
    }

    [Fact]
    public async Task Missing_user_is_not_found()
    {
        Assert.Null(await f.Store.GetAsync(999_999, default));
        var o = await f.Store.UpdateAccessAsync(999_999, new UpdateAccessCommand(["AUDITOR"], null, null, "test", null), default);
        Assert.Equal(OutcomeStatus.NotFound, o.Status);
    }
}

public sealed class RoleChangeTests(DbFixture f) : IClassFixture<DbFixture>
{
    [Fact]
    public async Task Changing_a_role_bumps_the_version_of_every_holder()
    {
        UserProfileDto? holder = null;
        for (long id = 1; id <= 100 && holder is null; id++)
        {
            var p = await f.Store.GetAsync(id, default);
            if (p is not null && p.Roles.Contains("CUSTOMER")) holder = p;
        }
        Assert.NotNull(holder);

        var o = await f.Store.UpdateRolePermissionsAsync("CUSTOMER", ["ACCOUNT_READ"], "test", "reduce", default);
        Assert.Equal(OutcomeStatus.Ok, o.Status);
        Assert.True(o.AffectedUsers > 0);

        var after = (await f.Store.GetAsync(holder!.Id, default))!;
        Assert.Equal(holder.Version + 1, after.Version);
        Assert.DoesNotContain("CARD_BLOCK", after.EffectivePermissions);
    }
}

public sealed class OutboxTests(DbFixture f) : IClassFixture<DbFixture>
{
    [Fact]
    public async Task Claims_are_exclusive_until_stale_and_acknowledged_rows_are_never_redelivered()
    {
        var before = (await f.Store.GetAsync(20, default))!;
        var target = before.Roles.SequenceEqual(["AUDITOR"]) ? new[] { "TELLER" } : new[] { "AUDITOR" };
        await f.Store.UpdateAccessAsync(20, new UpdateAccessCommand(target, null, null, "test", null), default);

        var a = await f.Outbox.ClaimBatchAsync("silo-a", 100, TimeSpan.FromSeconds(30), default);
        Assert.Single(a);
        Assert.Empty(await f.Outbox.ClaimBatchAsync("silo-b", 100, TimeSpan.FromSeconds(30), default)); // exclusive

        await Task.Delay(20);
        var stolen = await f.Outbox.ClaimBatchAsync("silo-b", 100, TimeSpan.Zero, default); // stale claim is recoverable
        Assert.Single(stolen);

        await f.Outbox.MarkDispatchedAsync([stolen[0].Id], default);
        await Task.Delay(20);
        Assert.Empty(await f.Outbox.ClaimBatchAsync("silo-c", 100, TimeSpan.Zero, default)); // acknowledged
    }
}
