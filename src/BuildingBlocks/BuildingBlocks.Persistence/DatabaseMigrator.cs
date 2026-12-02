using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Persistence;

/// <summary>Aplica as migrations pendentes de um DbContext de módulo (um por módulo habilitado).</summary>
public interface IDatabaseMigrator
{
    string Name { get; }

    Task MigrateAsync(CancellationToken cancellationToken);
}

internal sealed class DatabaseMigrator<TDbContext>(IServiceScopeFactory scopeFactory) : IDatabaseMigrator
    where TDbContext : DbContext
{
    public string Name => typeof(TDbContext).Name;

    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TDbContext>().Database.MigrateAsync(cancellationToken);
    }
}
