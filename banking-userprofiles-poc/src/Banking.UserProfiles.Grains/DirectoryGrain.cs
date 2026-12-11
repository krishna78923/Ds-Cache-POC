using System.Diagnostics;
using Banking.UserProfiles.Contracts;
using Orleans;
using Orleans.Concurrency;

namespace Banking.UserProfiles.Grains;

/// <summary>Stateless entry point for list/admin operations (scales out per silo; no per-key state).</summary>
[StatelessWorker]
public sealed class DirectoryGrain(IUserProfileStore store) : Grain, IDirectoryGrain
{
    public Task<UserPage> GetPageAsync(int page, int pageSize) => store.GetPageAsync(page, pageSize, CancellationToken.None);

    public Task<AccessCatalog> GetCatalogAsync() => store.GetCatalogAsync(CancellationToken.None);

    public Task<RoleUpdateOutcome> UpdateRolePermissionsAsync(string role, string[] permissions, string changedBy, string? reason) =>
        store.UpdateRolePermissionsAsync(role, permissions, changedBy, reason, CancellationToken.None);

    public Task PingAsync() => store.PingAsync(CancellationToken.None);

    /// <summary>Loads [startId, startId+count) through the grains so they become cached across the cluster.</summary>
    public async Task<WarmupResult> WarmupAsync(int count, long startId)
    {
        count = Math.Clamp(count, 1, 5000);
        var sw = Stopwatch.StartNew();
        var loaded = 0; var failed = 0;
        using var gate = new SemaphoreSlim(32);

        var tasks = Enumerable.Range(0, count).Select(async i =>
        {
            await gate.WaitAsync();
            try
            {
                var r = await GrainFactory.GetGrain<IUserProfileGrain>(startId + i).GetAsync(false);
                if (r.Profile is null) Interlocked.Increment(ref failed); else Interlocked.Increment(ref loaded);
            }
            catch { Interlocked.Increment(ref failed); }
            finally { gate.Release(); }
        });
        await Task.WhenAll(tasks);
        return new WarmupResult(count, loaded, failed, sw.ElapsedMilliseconds);
    }
}
