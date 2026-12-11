using Banking.UserProfiles.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Banking.UserProfiles.Persistence.Sqlite;

public static class ServiceCollectionExtensions
{
    /// <summary>Registers the SQLite adapters for the store ports. Swap this one call to move to SQL Server/Postgres.</summary>
    public static IServiceCollection AddSqliteUserProfileStore(this IServiceCollection services, string connectionString)
    {
        services.AddSingleton(new SqliteDb(connectionString));
        services.AddSingleton<IUserProfileStore, SqliteUserProfileStore>();
        services.AddSingleton<IOutboxStore, SqliteOutboxStore>();
        return services;
    }
}
