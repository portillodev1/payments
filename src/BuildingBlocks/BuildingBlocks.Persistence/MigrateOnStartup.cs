using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace BuildingBlocks.Persistence;

public static class MigrateOnStartupExtensions
{
    public const string ConfigKey = "Database:MigrateOnStartup";

    /// <summary>
    /// Aplica as migrations do DbContext no startup quando <c>Database:MigrateOnStartup=true</c>
    /// (Development e testes). Registre antes dos workers que usam o banco. Também registra o
    /// <see cref="IDatabaseMigrator"/> do DbContext, usado pelo modo <c>migrate</c> do Host.
    /// </summary>
    public static IServiceCollection AddMigrateOnStartup<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        services.AddSingleton<DatabaseMigrator<TDbContext>>();
        services.AddSingleton<IDatabaseMigrator>(sp => sp.GetRequiredService<DatabaseMigrator<TDbContext>>());
        services.AddHostedService<MigrateOnStartupService<TDbContext>>();
        return services;
    }
}

internal sealed class MigrateOnStartupService<TDbContext>(DatabaseMigrator<TDbContext> migrator, IConfiguration configuration)
    : IHostedService
    where TDbContext : DbContext
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!configuration.GetValue<bool>(MigrateOnStartupExtensions.ConfigKey))
            return;

        await migrator.MigrateAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
