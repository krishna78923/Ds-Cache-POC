using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Banking.UserProfiles.Client;

public static class ServiceCollectionExtensions
{
    /// <summary>Adds the User Profile API client, local cache and change-feed listener. Config section: "UserProfiles".</summary>
    public static IServiceCollection AddUserProfileClient(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<UserProfileClientOptions>(config.GetSection("UserProfiles"));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<LocalProfileCache>();
        services.AddSingleton<ProfileEventLog>();

        void Configure(IServiceProvider sp, HttpClient http, TimeSpan timeout)
        {
            var o = sp.GetRequiredService<IOptions<UserProfileClientOptions>>().Value;
            http.BaseAddress = new Uri(o.BaseUrl.TrimEnd('/') + "/");
            http.DefaultRequestHeaders.Add("X-Api-Key", o.ApiKey);
            http.Timeout = timeout;
        }

        services.AddHttpClient<UserProfileApiClient>((sp, http) => Configure(sp, http, TimeSpan.FromSeconds(10)));
        services.AddHttpClient(ProfileEventListener.HttpClientName, (sp, http) => Configure(sp, http, TimeSpan.FromSeconds(10)));

        if (config.GetValue("UserProfiles:StreamEvents", true))
            services.AddHostedService<ProfileEventListener>();
        return services;
    }
}
