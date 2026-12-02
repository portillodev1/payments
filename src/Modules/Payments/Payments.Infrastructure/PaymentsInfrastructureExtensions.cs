using BuildingBlocks.Messaging;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Payments.Application;
using Payments.Infrastructure.Persistence;

namespace Payments.Infrastructure;

public static class PaymentsInfrastructureExtensions
{
    /// <summary>DbContext no schema <c>payments</c> (histórico de migrations no próprio schema), migração no startup e outbox publisher.</summary>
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
        return services;
    }

    /// <summary>Consumer Kafka do módulo (grupo <paramref name="module"/>) com a inbox no schema <c>payments</c>.</summary>
    public static IServiceCollection AddPaymentsConsumer(this IServiceCollection services, string module, params string[] topics) =>
        services.AddKafkaConsumer<PaymentsDbContext>(module, topics);
}
