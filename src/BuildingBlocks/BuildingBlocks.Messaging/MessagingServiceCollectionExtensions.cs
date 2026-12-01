using BuildingBlocks.Messaging.Outbox;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging;

public static class MessagingServiceCollectionExtensions
{
    /// <summary>Registra as opções do Kafka e um producer único (Acks.All, idempotente) para o Host.</summary>
    public static IServiceCollection AddKafkaMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<KafkaOptions>(configuration.GetSection(KafkaOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IProducer<string, string>>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<KafkaOptions>>().Value;
            return new ProducerBuilder<string, string>(new ProducerConfig
            {
                BootstrapServers = options.BootstrapServers,
                Acks = Acks.All,
                EnableIdempotence = true,
                MessageTimeoutMs = options.MessageTimeoutMs,
            }).Build();
        });
        return services;
    }

    /// <summary>Publica no Kafka as linhas pendentes de <c>{schema}.outbox_messages</c> do DbContext.</summary>
    public static IServiceCollection AddOutboxPublisher<TDbContext>(this IServiceCollection services, string schema)
        where TDbContext : DbContext
    {
        services.AddHostedService(sp => ActivatorUtilities.CreateInstance<OutboxPublisher<TDbContext>>(sp, schema));
        return services;
    }
}
