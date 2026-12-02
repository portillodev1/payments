using Confluent.Kafka;
using Confluent.Kafka.Admin;
using BuildingBlocks.Abstractions;
using BuildingBlocks.Messaging.Consumer;
using BuildingBlocks.Messaging.Outbox;
using Npgsql;
using Payments.Contracts;
using Processing.Contracts;
using Testcontainers.Kafka;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;

namespace IntegrationTests.Infrastructure;

/// <summary>
/// Postgres, Kafka e Redis reais (Testcontainers), iniciados uma vez para toda a coleção "integration".
/// O Kafka roda com auto-criação de tópicos desligada e os mesmos tópicos do <c>kafka-init</c> do docker-compose.yml.
/// </summary>
public sealed class IntegrationFixture : IAsyncLifetime
{
    private static readonly string[] GatewayTopics =
    [
        PaymentsTopics.PaymentRequested,
        ProcessingTopics.PaymentAuthorized,
        ProcessingTopics.PaymentDeclined,
        "payments.payment-status-check-requested.v1",
        "payments.retry.1",
        "payments.retry.2",
        "payments.retry.3",
        "payments.dlq",
        "processing.retry.1",
        "processing.retry.2",
        "processing.retry.3",
        "processing.dlq",
    ];

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17.12")
        .WithDatabase("gateway")
        .WithUsername("gateway")
        .WithPassword("gateway")
        .Build();

    private readonly KafkaContainer _kafka = new KafkaBuilder("apache/kafka:4.4.0")
        .WithEnvironment("KAFKA_AUTO_CREATE_TOPICS_ENABLE", "false")
        .WithEnvironment("KAFKA_GROUP_INITIAL_REBALANCE_DELAY_MS", "0")
        .Build();

    private readonly RedisContainer _redis = new RedisBuilder("redis:7.4.8").Build();

    public string RedisConnectionString => _redis.GetConnectionString();

    public string KafkaBootstrapServers => _kafka.GetBootstrapAddress();

    /// <summary>Host completo (banco "gateway"): API, outbox publishers e consumers ligados.</summary>
    public GatewayFactory Gateway { get; private set; } = default!;

    /// <summary>Só a API (banco "gateway_api", sem publishers/consumers): estado do banco não muda por fluxo assíncrono.</summary>
    public GatewayFactory Api { get; private set; } = default!;

    /// <summary>Connection string para um banco do container (criado sob demanda por EF Migrate/EnsureCreated).</summary>
    public string ConnectionString(string database = "gateway") =>
        new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = database }.ConnectionString;

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _kafka.StartAsync(), _redis.StartAsync());
        foreach (var topic in GatewayTopics)
            await CreateTopicAsync(topic, partitions: 3);

        Gateway = new GatewayFactory(this, "gateway", backgroundWorkers: true);
        Api = new GatewayFactory(this, "gateway_api", backgroundWorkers: false);
    }

    public async Task DisposeAsync()
    {
        await Gateway.DisposeAsync();
        await Api.DisposeAsync();
        await _kafka.DisposeAsync();
        await _postgres.DisposeAsync();
        await _redis.DisposeAsync();
    }

    public async Task CreateTopicAsync(string topic, int partitions = 1)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = KafkaBootstrapServers }).Build();
        try
        {
            await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = partitions, ReplicationFactor = 1 }]);
        }
        catch (CreateTopicsException ex) when (ex.Results.All(r => r.Error.Code == ErrorCode.TopicAlreadyExists))
        {
        }
    }

    /// <summary>Cria os tópicos de falha do módulo (retry.1..3 e dlq), como o kafka-init faz para payments/processing.</summary>
    public async Task CreateFailureTopicsAsync(string module)
    {
        foreach (var topic in FailureTopics.All(module))
            await CreateTopicAsync(topic);
    }

    public async Task<DeliveryResult<string, string>> ProduceAsync(string topic, Message<string, string> message)
    {
        using var producer = new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = KafkaBootstrapServers }).Build();
        return await producer.ProduceAsync(topic, message);
    }

    /// <summary>Publica o evento como o OutboxPublisher faria: payload JSON e headers event-id/event-type.</summary>
    public Task<DeliveryResult<string, string>> PublishEventAsync<T>(T evt, string topic, string key)
        where T : IIntegrationEvent
    {
        var outbox = OutboxMessage.From(evt, topic, key);
        return ProduceAsync(topic, new Message<string, string>
        {
            Key = outbox.Key,
            Value = outbox.Payload,
            Headers = new Headers
            {
                { "event-id", System.Text.Encoding.UTF8.GetBytes(outbox.Id.ToString()) },
                { "event-type", System.Text.Encoding.UTF8.GetBytes(outbox.Type) },
            },
        });
    }

    /// <summary>Lê a primeira mensagem do tópico (desde o início) com um grupo descartável.</summary>
    public ConsumeResult<string, string> ConsumeFirst(string topic, TimeSpan timeout) => ConsumeFirstWhere(topic, _ => true, timeout);

    /// <summary>Lê o tópico desde o início até achar uma mensagem que satisfaça <paramref name="match"/>.</summary>
    public ConsumeResult<string, string> ConsumeFirstWhere(string topic, Func<Message<string, string>, bool> match, TimeSpan timeout)
    {
        using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig
        {
            BootstrapServers = KafkaBootstrapServers,
            GroupId = $"test-reader-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
        }).Build();
        consumer.Subscribe(topic);
        var deadline = DateTime.UtcNow + timeout;
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                var result = consumer.Consume(TimeSpan.FromMilliseconds(500));
                if (result is { IsPartitionEOF: false, Message: not null } && match(result.Message))
                    return result;
            }
        }
        finally
        {
            consumer.Close();
        }

        throw new TimeoutException($"Nenhuma mensagem compatível em '{topic}' em {timeout.TotalSeconds}s.");
    }

    /// <summary>Offset confirmado pelo grupo na partição do tópico, ou nulo se ainda não houve commit.</summary>
    public async Task<long?> CommittedOffsetAsync(string groupId, string topic, int partition = 0)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = KafkaBootstrapServers }).Build();
        var results = await admin.ListConsumerGroupOffsetsAsync(
            [new ConsumerGroupTopicPartitions(groupId, [new TopicPartition(topic, partition)])]);
        var offset = results.Single().Partitions.Single().Offset;
        return offset == Offset.Unset ? null : offset.Value;
    }
}

[CollectionDefinition(Name)]
public sealed class IntegrationCollection : ICollectionFixture<IntegrationFixture>
{
    public const string Name = "integration";
}
