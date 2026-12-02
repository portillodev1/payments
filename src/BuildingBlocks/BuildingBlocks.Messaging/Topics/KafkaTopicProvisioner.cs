using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Messaging.Topics;

/// <summary>Cria no Kafka os tópicos registrados pelos módulos que ainda não existem.</summary>
public interface IKafkaTopicProvisioner
{
    Task EnsureTopicsAsync(CancellationToken cancellationToken);
}

public static class KafkaTopicServiceCollectionExtensions
{
    /// <summary>Acrescenta tópicos à lista que o <see cref="IKafkaTopicProvisioner"/> garante (conjunto, sem repetição).</summary>
    public static IServiceCollection AddKafkaTopics(this IServiceCollection services, params string[] topics)
    {
        services.Configure<KafkaTopicOptions>(o => o.Names.UnionWith(topics));
        return services;
    }
}

/// <summary>
/// Lê os tópicos existentes e cria só os ausentes, com <see cref="KafkaTopicOptions.Partitions"/> partições e
/// fator de replicação <see cref="KafkaTopicOptions.ReplicationFactor"/>. Tópico existente nunca é alterado: com outro
/// número de partições, só loga warning. Broker inacessível falha depois de <c>Kafka:AdminTimeout</c>.
/// </summary>
internal sealed class KafkaTopicProvisioner(
    IOptions<KafkaOptions> kafka,
    IOptions<KafkaTopicOptions> topics,
    ILogger<KafkaTopicProvisioner> logger) : IKafkaTopicProvisioner
{
    public async Task EnsureTopicsAsync(CancellationToken cancellationToken)
    {
        var options = topics.Value;
        var timeout = kafka.Value.AdminTimeout;
        using var admin = new AdminClientBuilder(new AdminClientConfig
        {
            BootstrapServers = kafka.Value.BootstrapServers,
            SocketTimeoutMs = (int)timeout.TotalMilliseconds,
        }).Build();

        var existing = admin.GetMetadata(timeout).Topics
            .Where(t => t.Error.Code == ErrorCode.NoError)
            .ToDictionary(t => t.Topic, t => t.Partitions.Count);

        foreach (var name in options.Names.Where(existing.ContainsKey))
        {
            if (existing[name] != options.Partitions)
                logger.LogWarning(
                    "Tópico {Topic} já existe com {Actual} partições (esperado {Expected}); mantido como está.",
                    name, existing[name], options.Partitions);
        }

        var missing = options.Names.Where(n => !existing.ContainsKey(n)).Order(StringComparer.Ordinal).ToArray();
        if (missing.Length == 0)
        {
            logger.LogInformation("Tópicos Kafka: todos os {Count} já existem.", options.Names.Count);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await admin.CreateTopicsAsync(
                missing.Select(n => new TopicSpecification
                {
                    Name = n,
                    NumPartitions = options.Partitions,
                    ReplicationFactor = options.ReplicationFactor,
                }),
                new CreateTopicsOptions { RequestTimeout = timeout, OperationTimeout = timeout });
        }
        catch (CreateTopicsException ex) when (ex.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
            // Outro processo criou o tópico entre a leitura e a criação: o estado desejado já foi atingido.
        }

        logger.LogInformation("Tópicos Kafka criados: {Topics}.", string.Join(", ", missing));
    }
}
