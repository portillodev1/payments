using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application.Idempotency;
using StackExchange.Redis;

namespace Payments.Infrastructure.Redis;

internal static class RedisServiceCollectionExtensions
{
    /// <summary>
    /// Conexão Redis de <c>Redis:ConnectionString</c> (padrão <c>localhost:6379</c>) que não derruba o startup nem
    /// segura requisições com o Redis fora: sem abortar no connect, timeouts de 1 s e falha imediata enquanto
    /// desconectado (LCK-05).
    /// </summary>
    public static IServiceCollection AddRedisIdempotency(this IServiceCollection services)
    {
        services.AddSingleton<IConnectionMultiplexer>(sp =>
        {
            var options = ConfigurationOptions.Parse(
                sp.GetRequiredService<IConfiguration>()["Redis:ConnectionString"] ?? "localhost:6379");
            options.AbortOnConnectFail = false;
            options.ConnectTimeout = 1000;
            options.SyncTimeout = 1000;
            options.AsyncTimeout = 1000;
            options.BacklogPolicy = BacklogPolicy.FailFast;
            return ConnectionMultiplexer.Connect(options);
        });
        services.AddSingleton<RedisIdempotencyStore>();
        services.AddSingleton<IIdempotencyLock>(sp => sp.GetRequiredService<RedisIdempotencyStore>());
        services.AddSingleton<IIdempotencyCache>(sp => sp.GetRequiredService<RedisIdempotencyStore>());
        return services;
    }
}
