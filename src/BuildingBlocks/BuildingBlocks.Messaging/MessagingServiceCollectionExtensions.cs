using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.Outbox;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging;

public static class MessagingServiceCollectionExtensions
{
    /// <summary>Registra as opções do Kafka e um producer único (Acks.All, idempotente) para o Host.</summary>
    public static IServiceCollection AddKafkaMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<KafkaOptions>(configuration.GetSection(KafkaOptions.SectionName));
        services.Configure<RetryOptions>(configuration.GetSection(RetryOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IntegrationEventDispatcher>();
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

    /// <summary>
    /// Registra o consumer (BackgroundService) do módulo: consumer group = <paramref name="module"/>, tópicos
    /// originais, inbox em <c>inbox_messages</c> do <typeparamref name="TDbContext"/> do módulo e roteamento das
    /// falhas para <c>&lt;módulo&gt;.retry.1</c> / <c>&lt;módulo&gt;.dlq</c>.
    /// </summary>
    public static IServiceCollection AddKafkaConsumer<TDbContext>(this IServiceCollection services, string module, params string[] topics)
        where TDbContext : DbContext
    {
        // AddSingleton (não AddHostedService) para não deduplicar quando há um consumer por módulo.
        services.AddSingleton<IHostedService>(sp => ActivatorUtilities.CreateInstance<KafkaConsumerWorker>(
            sp,
            module,
            (IReadOnlyCollection<string>)topics,
            (IMessageProcessor)ActivatorUtilities.CreateInstance<MessageProcessor<TDbContext>>(sp),
            ActivatorUtilities.CreateInstance<FailureRouter>(sp, module)));
        return services;
    }

    /// <summary>Liga o evento (pelo header <c>event-type</c> = nome do tipo) ao handler, resolvido por escopo.</summary>
    public static IServiceCollection AddIntegrationEventHandler<TEvent, THandler>(this IServiceCollection services)
        where TEvent : IIntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        services.AddScoped<IIntegrationEventHandler<TEvent>, THandler>();
        services.AddSingleton(IntegrationEventRegistration.For<TEvent>());
        return services;
    }
}
