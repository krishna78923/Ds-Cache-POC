using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Orleans;
using Orleans.BroadcastChannel;
using Orleans.Runtime;

namespace Banking.UserProfiles.Grains;

/// <summary>
/// One grain per user = the distributed cache entry. Orleans places each activation on one of the silos.
/// Staleness is bounded three independent ways (defence in depth, because the broadcast is best effort):
///   1. Broadcast channel events evict immediately (fast path).
///   2. After RevalidateAfter a cheap version check detects changes the broadcast missed.
///   3. After AbsoluteTtl the profile is always reloaded.
/// Failures are never masked: if the database cannot be reached the call fails (fail closed).
/// </summary>
[ImplicitChannelSubscription]
public sealed class UserProfileGrain : Grain, IUserProfileGrain, IOnBroadcastChannelSubscribed
{
    private readonly IUserProfileStore _store;
    private readonly ProfileCacheRegistry _registry;
    private readonly ProfileCacheOptions _opts;
    private readonly IOutboxSignal _signal;
    private readonly TimeProvider _time;
    private readonly ILogger<UserProfileGrain> _log;

    private UserProfileDto? _profile;
    private DateTimeOffset _loadedAt;
    private DateTimeOffset _validatedAt;

    public UserProfileGrain(IUserProfileStore store, ProfileCacheRegistry registry, IOptions<ProfileCacheOptions> opts,
        IOutboxSignal signal, TimeProvider time, ILogger<UserProfileGrain> log)
    {
        _store = store; _registry = registry; _opts = opts.Value; _signal = signal; _time = time; _log = log;
    }

    private long UserId => this.GetPrimaryKeyLong();

    public override Task OnDeactivateAsync(DeactivationReason reason, CancellationToken cancellationToken)
    {
        _registry.Remove(UserId);
        return Task.CompletedTask;
    }

    public Task OnSubscribed(IBroadcastChannelSubscription subscription)
    {
        subscription.Attach<ProfileEvent>(OnBroadcastAsync, ex =>
        {
            _log.LogWarning(ex, "Broadcast channel error for user {UserId}", UserId);
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }

    public async Task<ProfileLookup> GetAsync(bool strong)
    {
        var now = _time.GetUtcNow();
        string source;

        if (_profile is null)
        {
            _registry.CountMiss();
            await LoadAsync();
            source = "db";
        }
        else if (now - _loadedAt >= _opts.AbsoluteTtl)
        {
            _registry.CountTtlExpiration();
            await LoadAsync();
            source = "db:ttl-expired";
        }
        else if (strong || now - _validatedAt >= _opts.RevalidateAfter)
        {
            _registry.CountRevalidation();
            var current = await _store.GetVersionAsync(UserId, CancellationToken.None);
            if (current == _profile!.Version)
            {
                _validatedAt = _time.GetUtcNow();
                source = "cache:revalidated";
            }
            else
            {
                _registry.CountRevalidationReload();
                await LoadAsync();
                source = "db:revalidated";
            }
        }
        else
        {
            _registry.CountHit();
            source = "cache";
        }

        if (_profile is null) // unknown user: do not cache negatives
        {
            DeactivateOnIdle();
            return new ProfileLookup(null, Info(source));
        }

        Touch();
        return new ProfileLookup(_profile, Info(source));
    }

    public async Task<UpdateOutcome> UpdateAccessAsync(UpdateAccessCommand command)
    {
        try
        {
            var outcome = await _store.UpdateAccessAsync(UserId, command, CancellationToken.None);
            if (outcome.Status == OutcomeStatus.Ok && outcome.Profile is not null)
            {
                var now = _time.GetUtcNow();
                _profile = outcome.Profile; _loadedAt = now; _validatedAt = now;
                Touch();
                _signal.Notify(); // wake the outbox dispatcher: broadcast goes out within milliseconds
            }
            else
            {
                _profile = null;
                DeactivateOnIdle();
            }
            return outcome;
        }
        catch
        {
            _profile = null; // unknown state after a failure: never keep serving it
            throw;
        }
    }

    public Task EvictAsync()
    {
        _profile = null;
        DeactivateOnIdle();
        return Task.CompletedTask;
    }

    private Task OnBroadcastAsync(ProfileEvent e)
    {
        _registry.CountBroadcast();
        if (_profile is null) return Task.CompletedTask;

        var stale = e.Kind switch
        {
            ProfileEventKind.UserChanged => e.UserId == UserId && e.Version > _profile.Version, // idempotent, reorder-safe
            ProfileEventKind.RoleChanged => _profile.Roles.Contains(e.RoleName ?? "", StringComparer.OrdinalIgnoreCase),
            ProfileEventKind.EvictAll => true,
            _ => false
        };

        if (stale)
        {
            _registry.CountBroadcastEviction();
            _profile = null;
            DeactivateOnIdle();
        }
        return Task.CompletedTask;
    }

    private async Task LoadAsync()
    {
        var p = await _store.GetAsync(UserId, CancellationToken.None);
        var now = _time.GetUtcNow();
        _profile = p; _loadedAt = now; _validatedAt = now;
    }

    private void Touch()
    {
        foreach (var victim in _registry.Touch(UserId))
            _ = GrainFactory.GetGrain<IUserProfileGrain>(victim).EvictAsync(); // LRU victims on this silo
    }

    private CacheInfo Info(string source) =>
        new(source, _registry.Node, _loadedAt, (long)(_time.GetUtcNow() - _loadedAt).TotalMilliseconds);
}
