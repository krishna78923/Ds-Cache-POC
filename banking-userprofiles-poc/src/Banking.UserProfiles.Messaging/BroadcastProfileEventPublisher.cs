using Banking.UserProfiles.Contracts;
using Orleans;
using Orleans.BroadcastChannel;

namespace Banking.UserProfiles.Messaging;

/// <summary>
/// Publishes to the Orleans broadcast channel: every activated grain of a type marked
/// [ImplicitChannelSubscription] receives the message (Guid.Empty = the single shared channel).
/// Best effort and non-persistent by design; durability comes from the outbox + version re-validation.
/// </summary>
public sealed class BroadcastProfileEventPublisher(IClusterClient client) : IProfileEventPublisher
{
    private static readonly ChannelId Channel = ChannelId.Create(ProfileChannel.Name, Guid.Empty);

    public async Task PublishAsync(ProfileEvent e, CancellationToken ct)
    {
        var provider = client.GetBroadcastChannelProvider(ProfileChannel.Name);
        var writer = provider.GetChannelWriter<ProfileEvent>(Channel);
        await writer.Publish(e);
    }
}
