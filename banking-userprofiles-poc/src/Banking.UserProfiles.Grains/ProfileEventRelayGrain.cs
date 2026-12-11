using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.Logging;
using Orleans;
using Orleans.BroadcastChannel;
using Orleans.Utilities;

namespace Banking.UserProfiles.Grains;

/// <summary>
/// Broadcast channels deliver to grains only, not to Orleans clients. This single grain subscribes to the
/// channel and forwards every event to client observers (the API instances), which fan out to consumers.
/// Observers expire unless they re-subscribe, so dead clients clean themselves up.
/// </summary>
[ImplicitChannelSubscription]
public sealed class ProfileEventRelayGrain : Grain, IProfileEventRelayGrain, IOnBroadcastChannelSubscribed
{
    private readonly ObserverManager<IProfileEventObserver> _observers;
    private readonly ILogger<ProfileEventRelayGrain> _log;

    public ProfileEventRelayGrain(ILogger<ProfileEventRelayGrain> log)
    {
        _log = log;
        _observers = new ObserverManager<IProfileEventObserver>(TimeSpan.FromMinutes(2), log);
    }

    public override Task OnActivateAsync(CancellationToken cancellationToken)
    {
        DelayDeactivation(TimeSpan.FromDays(30)); // keep the single relay resident
        return Task.CompletedTask;
    }

    public Task SubscribeAsync(IProfileEventObserver observer)
    {
        _observers.Subscribe(observer, observer);
        return Task.CompletedTask;
    }

    public Task OnSubscribed(IBroadcastChannelSubscription subscription)
    {
        subscription.Attach<ProfileEvent>(e =>
        {
            _observers.Notify(o => o.OnEvent(e));
            return Task.CompletedTask;
        }, ex =>
        {
            _log.LogWarning(ex, "Relay broadcast error");
            return Task.CompletedTask;
        });
        return Task.CompletedTask;
    }
}
