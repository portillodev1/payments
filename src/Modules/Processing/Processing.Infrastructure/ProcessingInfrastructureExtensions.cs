using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.DeadLetters;
using BuildingBlocks.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Processing.Application;
using Processing.Infrastructure.Acquirer;
using Processing.Infrastructure.Persistence;

namespace Processing.Infrastructure;

public static class ProcessingInfrastructureExtensions
{
    /// <summary>DbContext no schema <c>processing</c> (histórico de migrations no próprio schema), migração no startup, outbox publisher e cliente do adquirente.</summary>
    public static IServiceCollection AddProcessingInfrastructure(this IServiceCollection services)
    {
        // Connection string lida na resolução, não no registro: testes sobrescrevem a configuração depois do Register.
        services.AddDbContext<ProcessingDbContext>((sp, options) => options
            .UseNpgsql(
                sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway"),
                npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", ProcessingDbContext.Schema))
            .UseSnakeCaseNamingConvention());
        services.AddScoped<IProcessingDbContext>(sp => sp.GetRequiredService<ProcessingDbContext>());

        services.AddMigrateOnStartup<ProcessingDbContext>();
        services.AddOutboxPublisher<ProcessingDbContext>(ProcessingDbContext.Schema);
        services.AddAcquirerClient();
        return services;
    }

    /// <summary>Consumer Kafka do módulo (grupo <paramref name="module"/>) com a inbox no schema <c>processing</c>.</summary>
    public static IServiceCollection AddProcessingConsumer(this IServiceCollection services, string module, params string[] topics) =>
        services.AddKafkaConsumer<ProcessingDbContext>(module, topics);

    /// <summary>Admin da DLQ do módulo (<c>/admin/{module}/dead-letters</c>) sobre <c>processing.dead_letters</c>.</summary>
    public static IEndpointRouteBuilder MapProcessingDeadLetterAdmin(this IEndpointRouteBuilder endpoints, string module) =>
        endpoints.MapDeadLetterAdmin<ProcessingDbContext>(module);
}
