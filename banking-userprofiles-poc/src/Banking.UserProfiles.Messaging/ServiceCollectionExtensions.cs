using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Banking.UserProfiles.Messaging;

public static class ServiceCollectionExtensions
{
    /// <summary>Publisher only (used by the API for admin-triggered evictions).</summary>
    public static IServiceCollection AddProfileEventPublisher(this IServiceCollection services)
    {
        services.AddSingleton<IProfileEventPublisher, BroadcastProfileEventPublisher>();
        return services;
    }

    /// <summary>
    /// Silo side: signal + publisher + outbox dispatcher. Call AFTER UseOrleans() so the hosted service
    /// starts once the silo (and its IClusterClient) is running.
    /// </summary>
    public static IServiceCollection AddProfileMessaging(this IServiceCollection services, string owner)
    {
        services.AddSingleton<IOutboxSignal, OutboxSignal>();
        services.AddProfileEventPublisher();
        services.Configure<OutboxDispatcherOptions>(o => o.Owner = owner);
        services.AddHostedService<OutboxDispatcher>();
        return services;
    }
}
