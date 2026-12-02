using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.DeadLetters;
using BuildingBlocks.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Infrastructure.Persistence;
using Payments.Infrastructure.Redis;

namespace Payments.Infrastructure;

public static class PaymentsInfrastructureExtensions
{
    /// <summary>
    /// DbContext no schema <c>payments</c> (histórico de migrations no próprio schema), migração no startup, outbox
    /// publisher e lock/cache de idempotência no Redis.
    /// </summary>
    public static IServiceCollection AddPaymentsInfrastructure(this IServiceCollection services)
    {
        // Connection string lida na resolução, não no registro: testes sobrescrevem a configuração depois do Register.
        services.AddDbContext<PaymentsDbContext>((sp, options) => options
            .UseNpgsql(
                sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway"),
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", PaymentsDbContext.Schema))
            .UseSnakeCaseNamingConvention());
        services.AddScoped<IPaymentsDbContext>(sp => sp.GetRequiredService<PaymentsDbContext>());

        services.AddMigrateOnStartup<PaymentsDbContext>();
        services.AddOutboxPublisher<PaymentsDbContext>(PaymentsDbContext.Schema);
        services.AddRedisIdempotency();
        return services;
    }

    /// <summary>Consumer Kafka do módulo (grupo <paramref name="module"/>) com a inbox no schema <c>payments</c>.</summary>
    public static IServiceCollection AddPaymentsConsumer(this IServiceCollection services, string module, params string[] topics) =>
        services.AddKafkaConsumer<PaymentsDbContext>(module, topics);

    /// <summary>Admin da DLQ do módulo (<c>/admin/{module}/dead-letters</c>) sobre <c>payments.dead_letters</c>.</summary>
    public static IEndpointRouteBuilder MapPaymentsDeadLetterAdmin(this IEndpointRouteBuilder endpoints, string module) =>
        endpoints.MapDeadLetterAdmin<PaymentsDbContext>(module);
}
