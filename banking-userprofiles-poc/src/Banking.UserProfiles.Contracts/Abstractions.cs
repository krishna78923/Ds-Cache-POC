using Orleans;

namespace Banking.UserProfiles.Contracts;

public static class ProfileChannel
{
    /// <summary>Name of the Orleans broadcast channel (must match AddBroadcastChannel on every silo).</summary>
    public const string Name = "profile-events";
}

// ---------- Grain contracts (the only thing the API depends on) ----------

public interface IUserProfileGrain : IGrainWithIntegerKey
{
    /// <param name="strong">Skip the cache-trust window: verify the version against the database first.</param>
    Task<ProfileLookup> GetAsync(bool strong);
    Task<UpdateOutcome> UpdateAccessAsync(UpdateAccessCommand command);
    Task EvictAsync();
}

public interface IDirectoryGrain : IGrainWithIntegerKey
{
    Task<UserPage> GetPageAsync(int page, int pageSize);
    Task<AccessCatalog> GetCatalogAsync();
    Task<RoleUpdateOutcome> UpdateRolePermissionsAsync(string role, string[] permissions, string changedBy, string? reason);
    Task<WarmupResult> WarmupAsync(int count, long startId);
    Task PingAsync();
}

public interface IProfileEventObserver : IGrainObserver
{
    void OnEvent(ProfileEvent e);
}

/// <summary>Bridges the grain-only broadcast channel to Orleans clients (the API) via observers.</summary>
public interface IProfileEventRelayGrain : IGrainWithIntegerKey
{
    Task SubscribeAsync(IProfileEventObserver observer);
}

// ---------- Ports implemented by infrastructure modules ----------

public interface IUserProfileStore
{
    Task<UserProfileDto?> GetAsync(long id, CancellationToken ct);
    Task<long?> GetVersionAsync(long id, CancellationToken ct);
    Task<UserPage> GetPageAsync(int page, int pageSize, CancellationToken ct);
    Task<UpdateOutcome> UpdateAccessAsync(long id, UpdateAccessCommand command, CancellationToken ct);
    Task<RoleUpdateOutcome> UpdateRolePermissionsAsync(string role, string[] permissions, string changedBy, string? reason, CancellationToken ct);
    Task<AccessCatalog> GetCatalogAsync(CancellationToken ct);
    Task PingAsync(CancellationToken ct);
}

public interface IOutboxStore
{
    /// <summary>Atomically claims undispatched (or stale-claimed) rows so several silos can poll safely.</summary>
    Task<IReadOnlyList<OutboxMessage>> ClaimBatchAsync(string owner, int max, TimeSpan claimTimeout, CancellationToken ct);
    Task MarkDispatchedAsync(IReadOnlyCollection<long> ids, CancellationToken ct);
    Task<int> PurgeDispatchedAsync(TimeSpan olderThan, CancellationToken ct);
}

public interface IProfileEventPublisher
{
    Task PublishAsync(ProfileEvent e, CancellationToken ct);
}

/// <summary>In-process wake-up so the outbox dispatcher reacts immediately after a commit instead of waiting for its poll.</summary>
public interface IOutboxSignal
{
    void Notify();
    Task WaitAsync(TimeSpan timeout, CancellationToken ct);
}
