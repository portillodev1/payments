using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.DeadLetters;
using BuildingBlocks.Messaging.Outbox;
using BuildingBlocks.Messaging.Topics;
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
        services.Configure<KafkaTopicOptions>(configuration.GetSection(KafkaTopicOptions.SectionName));
        services.TryAddSingleton<IKafkaTopicProvisioner, KafkaTopicProvisioner>();
        services.AddOptions<RetryOptions>()
            .Bind(configuration.GetSection(RetryOptions.SectionName))
            .Validate(o => o.IsValid(), $"{RetryOptions.SectionName}:Delays precisa de {FailureTopics.MaxRetryLevel} atrasos, cada um em [0, 300 s).")
            .ValidateOnStart();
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
    /// Registra os consumers (BackgroundService) do módulo, todos com inbox em <c>inbox_messages</c> do
    /// <typeparamref name="TDbContext"/>: o principal (grupo <paramref name="module"/>, tópicos originais) e um por
    /// <c>&lt;módulo&gt;.retry.N</c> (grupo <c>&lt;módulo&gt;.retry</c>). Falhas seguem para o próximo nível ou para
    /// <c>&lt;módulo&gt;.dlq</c>, que é gravada em <c>dead_letters</c> (grupo <c>&lt;módulo&gt;.dlq-store</c>).
    /// Os tópicos assinados e os de falha entram na lista do <see cref="IKafkaTopicProvisioner"/>.
    /// </summary>
    public static IServiceCollection AddKafkaConsumer<TDbContext>(this IServiceCollection services, string module, params string[] topics)
        where TDbContext : DbContext
    {
        AddWorker<TDbContext>(services, module, module, topics, level: 0);
        for (var level = 1; level <= FailureTopics.MaxRetryLevel; level++)
            AddWorker<TDbContext>(services, module, $"{module}.retry", [FailureTopics.Retry(module, level)], level);
        services.AddSingleton<IHostedService>(sp => ActivatorUtilities.CreateInstance<DeadLetterStoreWorker<TDbContext>>(sp, module));
        services.AddKafkaTopics([.. topics, .. FailureTopics.All(module)]);
        return services;
    }

    private static void AddWorker<TDbContext>(IServiceCollection services, string module, string groupId, string[] topics, int level)
        where TDbContext : DbContext
    {
        // AddSingleton (não AddHostedService) para não deduplicar quando há vários consumers.
        services.AddSingleton<IHostedService>(sp => ActivatorUtilities.CreateInstance<KafkaConsumerWorker>(
            sp,
            groupId,
            (IReadOnlyCollection<string>)topics,
            level,
            (IMessageProcessor)ActivatorUtilities.CreateInstance<MessageProcessor<TDbContext>>(sp),
            ActivatorUtilities.CreateInstance<FailureRouter>(sp, module)));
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
